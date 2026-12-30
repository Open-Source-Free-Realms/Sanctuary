using System;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

using Sanctuary.Core.Configuration;
using Sanctuary.Database;
using Sanctuary.Game;
using Sanctuary.Packet.Common.Extensions;
using Sanctuary.Scripting;
using Sanctuary.UdpLibrary.Enumerations;

namespace Sanctuary.Gateway;

public class GatewayService : BackgroundService
{
    private static readonly TimeSpan DatabaseWaitTime = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan DatabaseRetryDelay = TimeSpan.FromSeconds(1);
    private const int ReconnectDelayMilliseconds = 5000;

    private readonly ILogger _logger;
    private readonly LoginClient _client;
    private readonly GatewayServer _server;
    private readonly IZoneManager _zoneManager;
    private readonly GatewayServerOptions _options;
    private readonly IServiceProvider _serviceProvider;
    private readonly IResourceManager _resourceManager;
    private readonly IScriptManager _scriptManager;
    private readonly IInteractionManager _interactionManager;
    private readonly IChatCommandManager _chatCommandManager;
    private readonly IHostApplicationLifetime _hostApplicationLifetime;
    private readonly IDbContextFactory<DatabaseContext> _dbContextFactory;

    public GatewayService(
        ILogger<GatewayService> logger,
        LoginClient client,
        GatewayServer server,
        IOptions<GatewayServerOptions> options,
        IZoneManager zoneManager,
        IServiceProvider serviceProvider,
        IResourceManager resourceManager,
        IScriptManager scriptManager,
        IInteractionManager interactionManager,
        IChatCommandManager ChatCommandManager,
        IDbContextFactory<DatabaseContext> dbContextFactory,
        IHostApplicationLifetime hostApplicationLifetime)
    {
        _logger = logger;
        _client = client;
        _server = server;
        _options = options.Value;
        _zoneManager = zoneManager;
        _serviceProvider = serviceProvider;
        _resourceManager = resourceManager;
        _scriptManager = scriptManager;
        _interactionManager = interactionManager;
        _chatCommandManager = ChatCommandManager;
        _dbContextFactory = dbContextFactory;
        _hostApplicationLifetime = hostApplicationLifetime;
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        _server.OnStopping();

        await Task.Delay(TimeSpan.FromSeconds(5), cancellationToken);
    }

    private static bool WaitForDatabase(DatabaseContext dbContext, CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + DatabaseWaitTime;

        while (!dbContext.Database.CanConnect())
        {
            if (DateTime.UtcNow >= deadline || cancellationToken.WaitHandle.WaitOne(DatabaseRetryDelay))
                return false;
        }

        return true;
    }

    protected override Task ExecuteAsync(CancellationToken cancellationToken)
    {
        // Check we can connect to the database.
        using var dbContext = _dbContextFactory.CreateDbContext();

        if (!WaitForDatabase(dbContext, cancellationToken))
        {
            _logger.LogCritical("Cannot start {server}, failed to connect to database.", nameof(GatewayServer));

            _hostApplicationLifetime.StopApplication();

            return Task.CompletedTask;
        }

        // Load resources.
        if (!_resourceManager.Load() || !_resourceManager.LoadNavMeshes())
        {
            _logger.LogCritical("Cannot start {server}, failed to load resources.", nameof(GatewayServer));

            _hostApplicationLifetime.StopApplication();

            return Task.CompletedTask;
        }

        // Load scripts.
        if (!_scriptManager.Load())
        {
            _logger.LogCritical("Cannot start {server}, failed to load scripts.", nameof(GatewayServer));

            _hostApplicationLifetime.StopApplication();

            return Task.CompletedTask;
        }

        // Load zones.
        if (!_zoneManager.Load())
        {
            _logger.LogCritical("Cannot start {server}, failed to load zones.", nameof(GatewayServer));

            _hostApplicationLifetime.StopApplication();

            return Task.CompletedTask;
        }

        // Load interactions.
        if (!_interactionManager.Load())
        {
            _logger.LogCritical("Cannot start {server}, failed to load interactions.", nameof(GatewayServer));

            _hostApplicationLifetime.StopApplication();

            return Task.CompletedTask;
        }

        // Load commands.
        if (!_chatCommandManager.Load())
        {
            _logger.LogCritical("Cannot start {server}, failed to load commands.", nameof(GatewayServer));

            _hostApplicationLifetime.StopApplication();

            return Task.CompletedTask;
        }

        // Register services on static packet handlers.
        _serviceProvider.ConfigurePacketHandlers();

        if (!_server.IsSocketBound)
        {
            _logger.LogCritical("Cannot start {server}. Port {port} could not be bound; is another instance still running?", nameof(GatewayServer), _options.Port);

            _hostApplicationLifetime.StopApplication();

            return Task.CompletedTask;
        }

        // Connect to the Login Server.

        var clientConnection = _client.EstablishConnection(_options.LoginGatewayAddress);

        if (clientConnection is null)
        {
            _logger.LogCritical("Cannot start {client}. Failed to create client connection.", nameof(LoginClient));

            _hostApplicationLifetime.StopApplication();

            return Task.CompletedTask;
        }

        _logger.LogInformation($"{nameof(GatewayServer)} started and is listening on port '{_options.Port}'.");

        _server.OnStarted();

        var nextConnectAttempt = 0L;

        // Main server loop.
        while (!cancellationToken.IsCancellationRequested)
        {
            if (clientConnection?.Status is null or Status.Disconnected && Environment.TickCount64 >= nextConnectAttempt)
            {
                clientConnection = _client.EstablishConnection(_options.LoginGatewayAddress);
                nextConnectAttempt = Environment.TickCount64 + ReconnectDelayMilliseconds;
            }

            var hadData = false;
            hadData |= _server.GiveTime();
            hadData |= _client.GiveTime();

            if (!hadData)
                Thread.Sleep(1);
        }

        return Task.CompletedTask;
    }
}