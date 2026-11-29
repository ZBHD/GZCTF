namespace GZCTF.AntiCheat;

public static class AcStartup
{
    public static IServiceCollection AddAntiCheat(this IServiceCollection services)
    {
        services.AddScoped<AcStore>();
        services.AddScoped<AcQuarantineService>();
        services.AddScoped<AcDetector>();
        services.AddScoped<AcEnforcement>();
        services.AddSingleton<AcSettings>();
        services.AddHostedService<AcSchemaBootstrap>();
        return services;
    }
}
