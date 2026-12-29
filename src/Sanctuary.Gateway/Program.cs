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
using Sanctuary.Game.Groups;
using Sanctuary.Game.MiniGames;
using Sanctuary.Game.MiniGames.CombatEncounters;
using Sanctuary.Game.Quests;
using Sanctuary.Gateway;
using Sanctuary.Scripting;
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

    configurationBuilder.AddJsonFile("gateway.json", optional: false, reloadOnChange: true);

    configurationBuilder.AddEnvironmentVariables();
});

builder.ConfigureServices((hostBuilderContext, serviceCollection) =>
{
    // Options
    serviceCollection.AddOptions<DatabaseOptions>()
        .BindConfiguration(DatabaseOptions.Section)
        .ValidateOnStart();

    serviceCollection.AddOptions<GatewayServerOptions>()
        .BindConfiguration(ServerOptions.Section)
        .ValidateOnStart();

    // Database
    serviceCollection.AddDatabase(hostBuilderContext.Configuration);

    // Server Options
    var serverOptions = hostBuilderContext.Configuration.GetSection(ServerOptions.Section).Get<GatewayServerOptions>();

    ArgumentNullException.ThrowIfNull(serverOptions);

    // LoginGateway UDP Client
    serviceCollection.AddSingleton(serviceProvider =>
    {
        var udpParams = new UdpParams(ManagerRole.ExternalClient)
        {
            KeepAliveDelay = 10000,
            ProtocolName = "LoginGateway"
        };

        return ActivatorUtilities.CreateInstance<LoginClient>(serviceProvider, udpParams);
    });

    // Gateway UDP Server
    serviceCollection.AddSingleton(serviceProvider =>
    {
        var udpParams = new UdpParams
        {
            CrcBytes = 2,
            NoDataTimeout = 30000,
            ReliableOverflowBytes = 32 * 1024 * 1024,
            MaxConnections = 2000,
            MaxConnectionsPerAddress = serverOptions.MaxConnectionsPerAddress,
            KeepAliveDelay = 29000,
            Port = serverOptions.Port,
            ProtocolName = "CGAPI_527",
            ParallelConnectionGiveTime = true,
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

        return ActivatorUtilities.CreateInstance<GatewayServer>(serviceProvider, udpParams);
    });

    serviceCollection.AddHostedService<GatewayService>();

    // Managers
    serviceCollection.AddSingleton<IZoneManager, ZoneManager>();
    serviceCollection.AddSingleton<IResourceManager, ResourceManager>();
    serviceCollection.AddSingleton<IScriptManager, ScriptManager>();
    serviceCollection.AddSingleton<IInteractionManager, InteractionManager>();
    serviceCollection.AddSingleton<ITradeSettlement, TradeSettlement>();
    serviceCollection.AddSingleton<TradeManager>();
    serviceCollection.AddSingleton<IChatCommandManager, ChatCommandManager>();
    serviceCollection.AddSingleton<IQuestManager, QuestManager>();
    serviceCollection.AddSingleton<IRewardManager, RewardManager>();
    serviceCollection.AddSingleton<IGroupManager, GroupManager>();
    serviceCollection.AddSingleton<IMiniGameClient, EncounterMiniGameClient>();
    serviceCollection.AddSingleton<IMiniGameFactory, CombatEncounterFactory>();
    serviceCollection.AddSingleton<IMiniGameManager, MiniGameManager>();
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

await host.RunAsync();
