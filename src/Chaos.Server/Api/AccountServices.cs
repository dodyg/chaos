using Chaos.Server.Data;
using Chaos.Server.Ports;

namespace Chaos.Server.Api;

public static class AccountServices
{
    public static IServiceCollection AddAccountServices(this IServiceCollection services) =>
        services.AddScoped<DeviceRegistration>().AddScoped<AccountDeletion>()
            .AddScoped<IAccountDeletionStore, EfAccountDeletionStore>().AddScoped<IStreamPublisher, EfStreamPublisher>();
}
