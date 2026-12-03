using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using PetroX.Api.Contracts;
using PetroX.Database;

namespace PetroX.Api.Infrastructure;

public static class ConnectionSetup
{
    public static void AddConnectionSetup(this IServiceCollection services)
    {
        services.AddSingleton<ConnectionSettings>();
        services.AddHttpClient("petrox-provider", client => client.Timeout = TimeSpan.FromSeconds(100))
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
    }

    public static void UseConnectionSetup(this WebApplication app)
    {
        app.UseWebSockets();
        app.Use(async (context, next) =>
        {
            var settings = context.RequestServices.GetRequiredService<ConnectionSettings>();
            if (context.Request.Headers["X-PetroX-Setup-Probe"] == settings.InstanceId)
            {
                await ApiErrorsMiddleware.Write(context, 400, ApiResponse.Failure(5032, "عنوان المزود يشير إلى خادم API نفسه؛ أدخل عنوان المزود الآخر."));
                return;
            }
            if (!settings.Configured && context.Request.Path == "/")
            { context.Response.Redirect("/connection/setup"); return; }
            if (settings.Current is { Mode: "remote" } remote && (context.Request.Path.StartsWithSegments("/api/v1") || context.Request.Path.StartsWithSegments("/hubs/messages")) &&
                !context.Request.Path.StartsWithSegments("/api/v1/setup") && context.Request.Path != "/api/v1/health")
            {
                if (context.WebSockets.IsWebSocketRequest) await ForwardSocketAsync(context, remote);
                else await ForwardAsync(context, remote, context.RequestServices.GetRequiredService<IHttpClientFactory>());
                return;
            }
            await next(context);
        });
    }

    public static void MapConnectionSetup(this WebApplication app)
    {
        app.MapGet("/connection/setup", async (HttpContext context, ConnectionSettings settings, IWebHostEnvironment env) =>
        {
            if (!ConnectionSettings.IsLocal(context)) return Results.StatusCode(403);
            context.Response.Headers.CacheControl = "no-store";
            context.Response.Headers["Content-Security-Policy"] = "default-src 'self'; script-src 'self'; style-src 'self'; frame-ancestors 'none'; base-uri 'self'; form-action 'self'";
            var html = await File.ReadAllTextAsync(Path.Combine(env.ContentRootPath, "Connection", "setup.html"), context.RequestAborted);
            return Results.Content(html.Replace("__SETUP_KEY__", settings.SetupKey), "text/html", Encoding.UTF8);
        }).AllowAnonymous().ExcludeFromDescription();
        app.MapGet("/api/v1/setup/status", (HttpContext context, ConnectionSettings settings) =>
            ConnectionSettings.IsLocal(context) ? Results.Ok(ApiResponse.Success(new { configured = settings.Configured, mode = settings.Mode, databaseSystem = "SqlServer" })) : Results.StatusCode(403))
            .AllowAnonymous().ExcludeFromDescription();

        foreach (var operation in new[] { "test", "save", "create-database" })
        {
            var action = operation;
            app.MapPost("/api/v1/setup/" + action, async (HttpContext context, ConnectionRequest request, ConnectionSettings settings, IHttpClientFactory clients) =>
            {
                if (!SetupAuthorized(context, settings)) return Results.StatusCode(403);
                var value = ConnectionSettings.Validate(request);
                if (action == "create-database")
                {
                    if (value.Mode != "sql") throw new ApiException(5032, "إنشاء قاعدة بيانات متاح لاتصال سيرفر قاعدة البيانات فقط.", "mode", 400);
                    await CreateDatabaseAsync(value, context.RequestAborted);
                    return Results.Ok(ApiResponse.Success(new { created = true }, ["تم إنشاء قاعدة البيانات. هي قاعدة فارغة؛ جهّز جداول PetroX الأساسية قبل استخدام العمليات."]));
                }
                var compatible = await TestAsync(value, clients, settings.InstanceId, context.RequestAborted);
                if (action == "save")
                    await settings.SaveAsync(value, context.RequestAborted);
                var message = !compatible
                    ? "نجح اتصال SQL Server، لكن قاعدة البيانات لا تحتوي جداول PetroX الأساسية. جهّز القاعدة قبل تسجيل الدخول."
                    : action != "save" ? "نجح فحص الاتصال."
                    : value.Mode == "sql"
                        ? "تم حفظ الاتصال؛ تُفحص تحديثات قاعدة البيانات تلقائياً عند تشغيل API، ويمكن فحصها وتنفيذها يدوياً من هذه الصفحة."
                        : "تم حفظ اتصال المزود ويستخدم API الإعدادات الجديدة مباشرة.";
                return Results.Ok(ApiResponse.Success(new { configured = action == "save", mode = value.Mode, compatible, redirect = "/" },
                    [message]));
            }).AllowAnonymous().ExcludeFromDescription();
        }

        app.MapPost("/api/v1/setup/migrations/preview", async (HttpContext context, ConnectionSettings settings,
            IHttpClientFactory clients, ApiSchema schema) =>
        {
            if (!SetupAuthorized(context, settings)) return Results.StatusCode(403);
            var value = settings.Current;
            if (value is null || value.Mode != "sql")
                throw new ApiException(5032, "احفظ اتصال SQL Server أولاً لفحص تحديثات قاعدة البيانات.", "mode", 409);
            if (!await TestAsync(value, clients, settings.InstanceId, context.RequestAborted))
                throw new ApiException(5035, "قاعدة البيانات لا تحتوي جداول PetroX الأساسية اللازمة للتحديث.", "database", 409);
            var pending = await schema.PendingAsync(context.RequestAborted);
            return Results.Ok(ApiResponse.Success(new { pending, pendingCount = pending.Count },
                pending.Count == 0 ? ["قاعدة البيانات متوافقة ولا توجد تحديثات معلّقة."] : ["تم فحص قاعدة البيانات. راجع قائمة التحديثات المعلّقة قبل تنفيذها."]));
        }).AllowAnonymous().ExcludeFromDescription();

        app.MapPost("/api/v1/setup/migrations/apply", async (HttpContext context, ConnectionSettings settings,
            IHttpClientFactory clients, ApiSchema schema) =>
        {
            if (!SetupAuthorized(context, settings)) return Results.StatusCode(403);
            var value = settings.Current;
            if (value is null || value.Mode != "sql")
                throw new ApiException(5032, "احفظ اتصال SQL Server أولاً لتنفيذ تحديثات قاعدة البيانات.", "mode", 409);
            if (!await TestAsync(value, clients, settings.InstanceId, context.RequestAborted))
                throw new ApiException(5035, "قاعدة البيانات لا تحتوي جداول PetroX الأساسية اللازمة للتحديث.", "database", 409);
            var applied = await schema.InitializeAsync(context.RequestAborted);
            return Results.Ok(ApiResponse.Success(new { appliedCount = applied },
                applied == 0 ? ["قاعدة البيانات محدثة بالفعل؛ لم تكن هناك تحديثات للتنفيذ."] : [$"تم تنفيذ {applied} تحديثاً بنجاح."]));
        }).AllowAnonymous().ExcludeFromDescription();

        if (!app.Services.GetRequiredService<ConnectionSettings>().Configured && app.Configuration.GetValue("Database:OpenSetupBrowser", true))
        {
            app.Lifetime.ApplicationStarted.Register(() =>
            {
                var address = app.Urls.FirstOrDefault(x => x.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) ?? app.Urls.FirstOrDefault() ?? "http://localhost:5088";
                var uri = new UriBuilder(address.Replace("0.0.0.0", "localhost").Replace("[::]", "localhost")) { Host = "localhost", Path = "/connection/setup" };
                try { Process.Start(new ProcessStartInfo(uri.Uri.AbsoluteUri) { UseShellExecute = true }); }
                catch (Exception error) { app.Logger.LogWarning("Could not open connection setup browser. Open {SetupUrl}. Error type={ErrorType}", uri.Uri.AbsoluteUri, error.GetType().Name); }
            });
        }
    }

    private static bool SetupAuthorized(HttpContext context, ConnectionSettings settings)
    {
        if (!ConnectionSettings.IsLocal(context) || context.Request.Headers["X-PetroX-Setup-Key"] != settings.SetupKey)
            return false;
        var origin = context.Request.Headers.Origin.ToString();
        return string.IsNullOrEmpty(origin) || origin == $"{context.Request.Scheme}://{context.Request.Host}";
    }

    private static async Task<bool> TestAsync(ConnectionValue value, IHttpClientFactory clients, string instanceId, CancellationToken ct)
    {
        try
        {
            if (value.Mode == "sql")
            {
                var builder = new SqlConnectionStringBuilder(value.ConnectionString) { ConnectTimeout = 6 };
                await using var connection = new SqlConnection(builder.ConnectionString);
                await connection.OpenAsync(ct);
                await using var command = new SqlCommand("SELECT CASE WHEN OBJECT_ID(N'dbo.tblUsers',N'U') IS NOT NULL AND (" + SchemaMigrationRunner.CheckTarget + ")=1 THEN 1 ELSE 0 END", connection) { CommandTimeout = 6 };
                return Convert.ToInt32(await command.ExecuteScalarAsync(ct)) == 1;
            }
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(new Uri(value.Url!), "api/v1/health"));
            request.Headers.Add("X-PetroX-Setup-Probe", instanceId);
            AddProviderAuthentication(request, value);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            using var response = await clients.CreateClient("petrox-provider").SendAsync(request, timeout.Token);
            if (!response.IsSuccessStatusCode) throw new ApiException(5033, "فشل فحص المزود؛ تحقق من العنوان وبيانات الدخول وحالة الخادم.", null, 400);
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(timeout.Token));
            if (!json.RootElement.TryGetProperty("data", out var data) || !data.TryGetProperty("service", out var service) || service.GetString() != "petroX_api")
                throw new ApiException(5033, "العنوان لا يعيد خدمة PetroX API متوافقة.", "url", 400);
            return true;
        }
        catch (SqlException) { throw new ApiException(5033, "تعذر الاتصال بقاعدة البيانات. تحقق من السيرفر والقاعدة والموثوقية وبيانات الدخول وإعداد التشفير.", null, 400); }
        catch (HttpRequestException) { throw new ApiException(5033, "تعذر الوصول إلى المزود؛ تحقق من العنوان والمنفذ والاتصال بالشبكة.", "url", 400); }
        catch (JsonException) { throw new ApiException(5033, "استجابة المزود ليست استجابة PetroX API صحيحة.", "url", 400); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new ApiException(5033, "انتهت مهلة فحص الاتصال. تحقق من توفر الخادم والمنفذ.", null, 400); }
    }

    private static async Task CreateDatabaseAsync(ConnectionValue value, CancellationToken ct)
    {
        var builder = new SqlConnectionStringBuilder(value.ConnectionString);
        var database = builder.InitialCatalog;
        builder.InitialCatalog = "master";
        builder.ConnectTimeout = 6;
        try
        {
            await using var connection = new SqlConnection(builder.ConnectionString);
            await connection.OpenAsync(ct);
            await using var exists = new SqlCommand("SELECT DB_ID(@database)", connection);
            exists.Parameters.AddWithValue("@database", database);
            if (await exists.ExecuteScalarAsync(ct) is not DBNull)
                throw new ApiException(5034, "توجد قاعدة بيانات بهذا الاسم بالفعل؛ اختر اسماً آخر أو افحص الاتصال بالقاعدة الموجودة.", "database", 409);
            await using var create = new SqlCommand("CREATE DATABASE [" + database.Replace("]", "]]") + "]", connection) { CommandTimeout = 60 };
            await create.ExecuteNonQueryAsync(ct);
        }
        catch (SqlException) { throw new ApiException(5033, "تعذر إنشاء قاعدة البيانات. تحقق من اتصال السيرفر وصلاحية إنشاء قواعد البيانات واسم القاعدة.", null, 400); }
    }

    private static void AddProviderAuthentication(HttpRequestMessage request, ConnectionValue value)
    {
        if (!string.IsNullOrEmpty(value.Username) && request.Headers.Authorization == null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(value.Username + ":" + value.Password)));
    }

    private static async Task ForwardAsync(HttpContext context, ConnectionValue value, IHttpClientFactory clients)
    {
        var hops = int.TryParse(context.Request.Headers["X-PetroX-Proxy-Hops"], out var count) ? count : 0;
        if (hops >= 3) throw new ApiException(5033, "تعذر الاتصال؛ يوجد تكرار في إعداد عناوين المزود.", null, 502);
        var target = new Uri(new Uri(value.Url!), context.Request.Path.Value!.TrimStart('/') + context.Request.QueryString);
        using var request = new HttpRequestMessage(new HttpMethod(context.Request.Method), target);
        if (context.Request.ContentLength > 0 || context.Request.Headers.ContainsKey("Transfer-Encoding")) request.Content = new StreamContent(context.Request.Body);
        foreach (var header in context.Request.Headers)
        {
            if (HopHeaders.Contains(header.Key) || header.Key.StartsWith("X-PetroX-Setup", StringComparison.OrdinalIgnoreCase) || header.Key.Equals("X-PetroX-Proxy-Hops", StringComparison.OrdinalIgnoreCase)) continue;
            if (!request.Headers.TryAddWithoutValidation(header.Key, header.Value.ToArray()) && request.Content != null) request.Content.Headers.TryAddWithoutValidation(header.Key, header.Value.ToArray());
        }
        request.Headers.Add("X-PetroX-Proxy-Hops", (hops + 1).ToString());
        AddProviderAuthentication(request, value);
        try
        {
            using var response = await clients.CreateClient("petrox-provider").SendAsync(request, HttpCompletionOption.ResponseHeadersRead, context.RequestAborted);
            context.Response.StatusCode = (int)response.StatusCode;
            foreach (var header in response.Headers.Concat(response.Content.Headers))
                if (!HopHeaders.Contains(header.Key)) context.Response.Headers[header.Key] = header.Value.ToArray();
            await response.Content.CopyToAsync(context.Response.Body, context.RequestAborted);
        }
        catch (HttpRequestException) { throw new ApiException(5033, "تعذر الوصول إلى مزود PetroX API.", null, 502); }
        catch (OperationCanceledException) when (!context.RequestAborted.IsCancellationRequested) { throw new ApiException(5033, "انتهت مهلة الاتصال بمزود PetroX API.", null, 504); }
    }

    private static readonly HashSet<string> HopHeaders = new(StringComparer.OrdinalIgnoreCase)
    { "Host", "Connection", "Transfer-Encoding", "Content-Length", "Keep-Alive", "Upgrade", "TE", "Trailer", "Proxy-Authenticate", "Proxy-Authorization" };

    private static async Task ForwardSocketAsync(HttpContext context, ConnectionValue value)
    {
        var hops = int.TryParse(context.Request.Headers["X-PetroX-Proxy-Hops"], out var count) ? count : 0;
        if (hops >= 3) throw new ApiException(5033, "يوجد تكرار في إعداد عناوين المزود.", null, 502);
        var uri = new UriBuilder(new Uri(new Uri(value.Url!), context.Request.Path.Value!.TrimStart('/') + context.Request.QueryString));
        uri.Scheme = uri.Scheme == "https" ? "wss" : "ws";
        using var upstream = new ClientWebSocket();
        var authorization = context.Request.Headers.Authorization.ToString();
        if (string.IsNullOrEmpty(authorization) && !string.IsNullOrEmpty(value.Username))
            authorization = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(value.Username + ":" + value.Password));
        if (!string.IsNullOrEmpty(authorization)) upstream.Options.SetRequestHeader("Authorization", authorization);
        upstream.Options.SetRequestHeader("X-PetroX-Proxy-Hops", (hops + 1).ToString());
        foreach (var protocol in context.WebSockets.WebSocketRequestedProtocols) upstream.Options.AddSubProtocol(protocol);
        try { await upstream.ConnectAsync(uri.Uri, context.RequestAborted); }
        catch (WebSocketException) { throw new ApiException(5033, "تعذر فتح قناة الإشعارات لدى المزود.", null, 502); }
        using var downstream = await context.WebSockets.AcceptWebSocketAsync(upstream.SubProtocol);
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
        var outbound = PumpSocketAsync(downstream, upstream, lifetime.Token);
        var inbound = PumpSocketAsync(upstream, downstream, lifetime.Token);
        await Task.WhenAny(outbound, inbound);
        // Let the opposite direction carry the close acknowledgement before disposing sockets.
        await Task.WhenAny(Task.WhenAll(outbound, inbound), Task.Delay(TimeSpan.FromSeconds(5), lifetime.Token));
        lifetime.Cancel();
        try { await Task.WhenAll(outbound, inbound); }
        catch (OperationCanceledException) { }
        catch (WebSocketException) { }
    }

    private static async Task PumpSocketAsync(WebSocket source, WebSocket destination, CancellationToken ct)
    {
        var buffer = new byte[16 * 1024];
        while (!ct.IsCancellationRequested && source.State is WebSocketState.Open or WebSocketState.CloseSent)
        {
            var result = await source.ReceiveAsync(new ArraySegment<byte>(buffer), ct);
            if (result.MessageType == WebSocketMessageType.Close)
            {
                if (destination.State is WebSocketState.Open or WebSocketState.CloseReceived)
                    await destination.CloseOutputAsync(result.CloseStatus ?? WebSocketCloseStatus.NormalClosure, result.CloseStatusDescription, ct);
                return;
            }
            await destination.SendAsync(new ArraySegment<byte>(buffer, 0, result.Count), result.MessageType, result.EndOfMessage, ct);
        }
    }
}
