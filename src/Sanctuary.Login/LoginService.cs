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
using Sanctuary.Login.Handlers;
using Sanctuary.Packet.Common.Extensions;

namespace Sanctuary.Login;

public class LoginService : BackgroundService
{
    private readonly ILogger _logger;
    private readonly LoginServer _loginServer;
    private readonly GatewayServer _gatewayServer;
    private readonly LoginServerOptions _options;
    private readonly IServiceProvider _serviceProvider;
    private readonly IResourceManager _resourceManager;
    private readonly IHostApplicationLifetime _hostApplicationLifetime;
    private readonly IDbContextFactory<DatabaseContext> _dbContextFactory;

    public LoginService(ILogger<LoginService> logger, IOptions<LoginServerOptions> options, IServiceProvider serviceProvider, IDbContextFactory<DatabaseContext> dbContextFactory, IResourceManager resourceManager, LoginServer loginServer, GatewayServer gatewayServer, IHostApplicationLifetime hostApplicationLifetime)
    {
        _logger = logger;
        _options = options.Value;
        _loginServer = loginServer;
        _gatewayServer = gatewayServer;
        _serviceProvider = serviceProvider;
        _resourceManager = resourceManager;
        _dbContextFactory = dbContextFactory;
        _hostApplicationLifetime = hostApplicationLifetime;
    }

    protected override Task ExecuteAsync(CancellationToken cancellationToken)
    {
        // Test we can connect to the database.
        using var dbContext = _dbContextFactory.CreateDbContext();

        try
        {
            dbContext.Database.Migrate();
        }
        catch (Exception ex)
        {
            _logger.LogCritical(ex, "Cannot start {server}. Failed to reach database.", nameof(LoginService));

            _hostApplicationLifetime.StopApplication();

            return Task.CompletedTask;
        }

        // Load resources.
        if (!_resourceManager.Load())
        {
            _logger.LogCritical("Cannot start {server}. Failed to load resource(s).", nameof(LoginService));

            _hostApplicationLifetime.StopApplication();

            return Task.CompletedTask;
        }

        // Register services on static packet handlers.
        _serviceProvider.ConfigurePacketHandlers();

        if (!_loginServer.IsSocketBound || !_gatewayServer.IsSocketBound)
        {
            _logger.LogCritical("Cannot start {server}. Port {port} or {gatewayPort} could not be bound; is another instance still running?",
                nameof(LoginServer), _options.Port, _options.LoginGatewayPort);

            _hostApplicationLifetime.StopApplication();

            return Task.CompletedTask;
        }

        _logger.LogInformation($"{nameof(LoginServer)} started and is listening on port '{_options.Port}'.");
        _logger.LogInformation($"{nameof(GatewayServer)} started and is connecting to address '{_options.LoginGatewayPort}'.");

        // Main server loop.
        while (!cancellationToken.IsCancellationRequested)
        {
            var hadData = false;
            hadData |= _loginServer.GiveTime();
            hadData |= _gatewayServer.GiveTime();

            try
            {
                CharacterLoginRequestHandler.ProcessPendingLogins();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to process pending logins.");
            }

            if (!hadData)
                Thread.Sleep(1);
        }

        return Task.CompletedTask;
    }
}