using System;
using System.Globalization;

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

using NLog.Extensions.Logging;

using Sanctuary.Core.Configuration;
using Sanctuary.Core.Extensions;
using Sanctuary.Database;
using Sanctuary.Game;
using Sanctuary.Login;
using Sanctuary.Packet.Common.Extensions;
using Sanctuary.UdpLibrary.Configuration;
using Sanctuary.UdpLibrary.Enumerations;

CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.InvariantCulture;

var builder = new HostBuilder();

builder.ConfigureHostConfiguration((configurationBuilder) =>
{
    configurationBuilder.AddEnvironmentVariables("DOTNET_");
});

builder.ConfigureAppConfiguration((hostBuilderContext, configurationBuilder) =>
{
    if (hostBuilderContext.HostingEnvironment.IsDevelopment())
        configurationBuilder.AddUserSecrets<Program>();
    else
        configurationBuilder.AddJsonFile("database.json", optional: true);

    configurationBuilder.AddJsonFile("login.json", optional: false, reloadOnChange: true);

    configurationBuilder.AddEnvironmentVariables();
});

builder.ConfigureServices((hostBuilderContext, serviceCollection) =>
{
    // Options
    serviceCollection.AddOptions<DatabaseOptions>()
        .BindConfiguration(DatabaseOptions.Section)
        .ValidateOnStart();

    serviceCollection.AddOptions<LoginServerOptions>()
        .BindConfiguration(ServerOptions.Section)
        .ValidateOnStart();

    // Database
    serviceCollection.AddDatabase(hostBuilderContext.Configuration);

    // Server Options
    var serverOptions = hostBuilderContext.Configuration.GetSection(ServerOptions.Section).Get<LoginServerOptions>();

    ArgumentNullException.ThrowIfNull(serverOptions);

    // LoginGateway UDP Server
    serviceCollection.AddSingleton(serviceProvider =>
    {
        var udpParams = new UdpParams(ManagerRole.ExternalServer)
        {
#if DEBUG
            NoDataTimeout = 0,
#endif
            MaxConnectionsPerAddress = serverOptions.MaxConnectionsPerAddress,
            KeepAliveDelay = 10000,
            ProtocolName = "LoginGateway",
            Port = serverOptions.LoginGatewayPort,
            IncomingLogicalPacketMax = 1024 * 1024,
#if !DEBUG
            DropConnectionOnError = true,
#endif
        };

        return ActivatorUtilities.CreateInstance<GatewayServer>(serviceProvider, udpParams);
    });

    // Login UDP Server
    serviceCollection.AddSingleton(serviceProvider =>
    {
        var udpParams = new UdpParams
        {
            CrcBytes = 2,
            NoDataTimeout = 90000,
            MaxConnections = 2000,
            MaxConnectionsPerAddress = serverOptions.MaxConnectionsPerAddress,
            KeepAliveDelay = 29000,
            Port = serverOptions.Port,
            ProtocolName = "LoginUdp_6",
            IncomingLogicalPacketMax = 1024 * 1024,
#if !DEBUG
            DropConnectionOnError = true,
#endif
        };

        if (serverOptions.UseCompression)
        {
            udpParams.EncryptMethod[0] = EncryptMethod.UserSupplied;
            udpParams.UserSuppliedEncryptExpansionBytes = 1;
        }

        return ActivatorUtilities.CreateInstance<LoginServer>(serviceProvider, udpParams);
    });

    serviceCollection.AddHostedService<LoginService>();

    // Managers
    serviceCollection.AddSingleton<IResourceManager, ResourceManager>();
});

builder.ConfigureLogging((hostBuilderContext, loggingBuilder) =>
{
    loggingBuilder.ClearProviders();

#if DEBUG
    loggingBuilder.SetMinimumLevel(LogLevel.Debug);
#endif

    var nlogConfigFile = hostBuilderContext.HostingEnvironment.IsDevelopment()
        ? "NLog.Development.config"
        : "NLog.config";

    loggingBuilder.AddNLog(nlogConfigFile);
});

var host = builder.Build();

// Packet Handlers
host.Services.ConfigurePacketHandlers();

await host.RunAsync();