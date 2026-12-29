using System;
using System.Linq;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

using Sanctuary.Core.Configuration;
using Sanctuary.Database;
using Sanctuary.Packet;
using Sanctuary.Packet.Common;
using Sanctuary.Packet.Common.Attributes;

namespace Sanctuary.Login.Handlers;

[PacketHandler]
public static class LoginRequestHandler
{
    // How long the reply gets to reach the client before a refused login is disconnected.
    private const int DisconnectFlushMilliseconds = 1000;

    private static ILogger _logger = null!;
    private static LoginServerOptions _options = null!;
    private static IDbContextFactory<DatabaseContext> _dbContextFactory = null!;

    public static void ConfigureServices(IServiceProvider serviceProvider)
    {
        var loggerFactory = serviceProvider.GetRequiredService<ILoggerFactory>();
        _logger = loggerFactory.CreateLogger(nameof(LoginRequestHandler));

        _dbContextFactory = serviceProvider.GetRequiredService<IDbContextFactory<DatabaseContext>>();

        var options = serviceProvider.GetRequiredService<IOptionsMonitor<LoginServerOptions>>();
        _options = options.CurrentValue;
        options.OnChange(o => _options = o);
    }

    public static bool HandlePacket(LoginConnection connection, Span<byte> data)
    {
        if (!LoginRequest.TryDeserialize(data, out var packet))
        {
            _logger.LogError("Failed to deserialize {packet}.", nameof(LoginRequest));
            connection.Disconnect();
            return false;
        }

        _logger.LogTrace("Received {name} packet. ( {packet} )", nameof(LoginRequest), packet);

        var loginReply = new LoginReply();

        // Have we already logged-in?
        if (connection.UserId > 0)
        {
            connection.Send(loginReply);

            _logger.LogWarning("User tried to login twice. ( UserId: {UserId}, Session: {session} )", connection.UserId, packet.Session);

            return true;
        }

        using var dbContext = _dbContextFactory.CreateDbContext();

        var user = dbContext.Users.SingleOrDefault(x => x.Session == packet.Session);

        if (user is null
#if !DEBUG
            || !user.SessionCreated.HasValue
#endif
            )
        {
            connection.Send(loginReply);

            _logger.LogWarning("User tried to login with an invalid session. ( Session: {session} )", packet.Session);

            connection.Disconnect(DisconnectFlushMilliseconds);

            return true;
        }

#if !DEBUG
        if ((DateTimeOffset.UtcNow - user.SessionCreated.Value).TotalMinutes > 5)
        {
            connection.Send(loginReply);

            _logger.LogWarning("User tried to login with an expired session. ( Session: {session}, SessionCreated: {sessionCreated} )", packet.Session, user.SessionCreated);

            connection.Disconnect(DisconnectFlushMilliseconds);

            return true;
        }

        user.Session = null;
        user.SessionCreated = null;
#endif

        user.LastLogin = DateTimeOffset.UtcNow;

        if (dbContext.SaveChanges() <= 0)
        {
            connection.Send(loginReply);

            connection.Disconnect(DisconnectFlushMilliseconds);

            return true;
        }

        if (_options.IsLocked && !user.IsAdmin)
        {
            loginReply.Status = 2;

            connection.Send(loginReply);

            return true;
        }

        connection.UserId = user.Id;

        loginReply.LoggedIn = true;
        loginReply.Status = 1;
        loginReply.IsMember = user.IsMember;

        var accountInfo = new AccountInfo
        {
            IsMember = user.IsMember,
            MaxCharacters = user.MaxCharacters,
            IsAdminAccount = user.IsAdmin
        };

        loginReply.Payload = accountInfo.Serialize();

        connection.Send(loginReply);

        return true;
    }
}