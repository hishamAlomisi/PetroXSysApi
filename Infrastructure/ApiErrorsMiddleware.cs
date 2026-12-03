using System.Text.Json;
using Microsoft.Data.SqlClient;
using PetroX.Api.Contracts;

namespace PetroX.Api.Infrastructure;

public sealed class ApiErrorsMiddleware(RequestDelegate next, ILogger<ApiErrorsMiddleware> logger)
{
    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await next(context);
            if (!context.Response.HasStarted && context.Response.StatusCode == 404)
                await Write(context, 404, ApiResponse.Failure(4040, "الطلب المطلوب غير موجود."));
            else if (!context.Response.HasStarted && context.Response.StatusCode == 405)
                await Write(context, 405, ApiResponse.Failure(4050, "طريقة إرسال الطلب غير متاحة لهذا المسار. راجع إعدادات التطبيق."));
        }
        catch (ApiException ex) { await Write(context, ex.HttpStatus, ApiResponse.Failure(ex.StatusCode, ex.Message, ex.Field, ex.Details)); }
        catch (BadHttpRequestException) { await Write(context, 400, ApiResponse.Failure(4000, "بيانات الطلب غير مكتملة أو غير صالحة.")); }
        catch (JsonException) { await Write(context, 400, ApiResponse.Failure(4000, "صيغة البيانات المرسلة غير صالحة.")); }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested) { }
        catch (SqlException ex)
        {
            logger.LogError("Database operation failed. SQL number={SqlNumber}, request={TraceId}", ex.Number, context.TraceIdentifier);
            var conflict = ex.Number is 2601 or 2627 or 1205;
            await Write(context, conflict ? 409 : 503, ApiResponse.Failure(conflict ? 4090 : 5030,
                conflict ? "تعارضت العملية مع طلب آخر. حدّث البيانات وأعد المحاولة بنفس رقم الطلب." : "تعذّر إكمال الطلب من قاعدة البيانات. حاول مرة أخرى بعد قليل."));
        }
        catch (Exception ex)
        {
            logger.LogError("Request failed. Type={Type}, request={TraceId}", ex.GetType().Name, context.TraceIdentifier);
            await Write(context, 500, ApiResponse.Failure(5000, "حدث خطأ أثناء تنفيذ الطلب. راجع مسؤول النظام مع رقم المتابعة " + context.TraceIdentifier + "."));
        }
    }
    public static async Task Write(HttpContext context, int httpStatus, ApiResponse response)
    {
        if (context.Response.HasStarted) return;
        context.Response.StatusCode = httpStatus;
        await context.Response.WriteAsJsonAsync(response);
    }
}
