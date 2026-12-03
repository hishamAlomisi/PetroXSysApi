using PetroX.Database;

namespace PetroX.Api.Infrastructure;

public sealed class ApiSchema(Db db, IWebHostEnvironment environment)
{
    public async Task<int> InitializeAsync(CancellationToken ct = default)
    {
        var scripts = Scripts();
        await using var connection = await db.OpenAsync(ct);
        return await SchemaMigrationRunner.ApplyAsync(connection, scripts.Keys, key => scripts[key](), null, ct);
    }

    public async Task<IReadOnlyList<string>> PendingAsync(CancellationToken ct = default)
    {
        var scripts = Scripts();
        await using var connection = await db.OpenAsync(ct);
        return await SchemaMigrationRunner.PendingAsync(connection, scripts.Keys, key => scripts[key](), ct);
    }

    private Dictionary<string, Func<string>> Scripts()
    {
        var scripts = SchemaMigrationRunner.EmbeddedScripts();
        var directory = Path.Combine(environment.ContentRootPath, "Database");
        if (Directory.Exists(directory))
            foreach (var file in Directory.EnumerateFiles(directory, "*.sql", SearchOption.AllDirectories))
            {
                string key = Path.GetRelativePath(directory, file).Replace(Path.DirectorySeparatorChar, '/');
                scripts[key] = () => File.ReadAllText(file);
            }
        return scripts;
    }
}
