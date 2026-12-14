namespace Intake.Service;

/// <summary>File locations from the "Intake" section. Relative paths start at the content root.</summary>
public sealed record IntakePaths(string CapacityConfig, string Messages, string Database, string Decisions)
{
    public static IntakePaths From(IConfiguration configuration, IHostEnvironment environment)
    {
        var section = configuration.GetSection("Intake");
        var bundled = Path.Combine(AppContext.BaseDirectory, "data");

        return new(
            Get("CapacityConfig", Path.Combine(bundled, "capacity-config.json")),
            Get("Messages", Path.Combine(bundled, "order-messages.json")),
            Get("Database", "runtime/intake.db"),
            Get("Decisions", "runtime/decisions.jsonl"));

        string Get(string key, string fallback) =>
            Path.GetFullPath(section[key] ?? fallback, environment.ContentRootPath);
    }
}
