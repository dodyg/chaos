namespace Chaos.Server.Api;

public static class AccountServices
{
    public static IServiceCollection AddAccountServices(this IServiceCollection services) =>
        services.AddScoped<DeviceRegistration>().AddScoped<AccountDeletion>();
}
