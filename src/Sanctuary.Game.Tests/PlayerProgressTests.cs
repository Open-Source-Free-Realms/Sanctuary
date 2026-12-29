using System;
using System.IO;
using System.Linq;
using System.Threading;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

using Sanctuary.Core.Helpers;
using Sanctuary.Database;
using Sanctuary.Database.Entities;
using Sanctuary.Database.Sqlite;
using Sanctuary.Game.Entities;
using Sanctuary.Packet.Common;

namespace Sanctuary.Game.Tests;

[TestClass]
public sealed class PlayerProgressTests
{
    private sealed class Factory(DbContextOptions options) : IDbContextFactory<DatabaseContext>
    {
        public DatabaseContext CreateDbContext() => new SqliteDatabaseContext(options);
    }

    private static Factory CreateDatabase(SqliteConnection connection)
    {
        connection.Open();

        var factory = new Factory(new DbContextOptionsBuilder<SqliteDatabaseContext>().UseSqlite(connection).Options);

        using var dbContext = factory.CreateDbContext();
        dbContext.Database.Migrate();
        dbContext.Users.Add(new DbUser { Id = 1, Username = "progress-test", Password = "test", Created = DateTimeOffset.UtcNow });

        foreach (var id in new ulong[] { 1, 2 })
            dbContext.Characters.Add(new DbCharacter { Id = id, UserId = 1, FirstName = "Player" + id, Head = "head", HeadId = 1, Hair = "hair", HairId = 1, SkinTone = "skin", SkinToneId = 1 });

        dbContext.SaveChanges();

        return factory;
    }

    [TestMethod]
    [DataRow(1, 0, 122, true, 1, 122, 40)]
    [DataRow(1, 0, 300, true, 2, 0, 0)]
    [DataRow(1, 50, 750, true, 3, 100, 20)]
    [DataRow(19, 900, 5000, true, 20, 0, 0)]
    [DataRow(20, 0, 100, false, 20, 0, 0)]
    [DataRow(1, 0, 0, false, 1, 0, 0)]
    public void TryGrantExperience_LevelsTheJobUpAndSavesIt(int level, int stars, int amount, bool granted, int expectedLevel, int expectedStars, int expectedPercent)
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        var factory = CreateDatabase(connection);

        using (var dbContext = factory.CreateDbContext())
        {
            dbContext.Profiles.Add(new DbProfile { Id = 12, CharacterId = 1, Level = level, LevelXP = stars });
            dbContext.Profiles.Add(new DbProfile { Id = 12, CharacterId = 2, Level = 1 });
            dbContext.SaveChanges();
        }

        using var zone = TestZone.Create();
        Assert.IsTrue(zone.Resources.RankLevels.Load(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../Resources/RankLevels.json"))));

        var player = new Player(zone, new OfflineConnection(), zone.Resources, null!) { Guid = GuidHelper.GetPlayerGuid(1), CharacterId = 1, ActiveProfileId = 99 };
        var profile = new ClientPcProfile { Id = 12, Rank = level, StarsAvailable = zone.Resources.RankLevels.GetTotalStars(level) + stars };
        player.Profiles.Add(profile);

        var rewardManager = new RewardManager(NullLogger<RewardManager>.Instance, zone.Resources, factory);

        Assert.AreEqual(granted, rewardManager.TryGrantExperience(player, 12, amount));
        rewardManager.FinishExperience(player);
        Assert.IsFalse(rewardManager.TryGrantExperience(player, 12, 1), "Nothing is earned after the last save.");

        using var saved = factory.CreateDbContext();
        var dbProfile = saved.Profiles.Single(x => x.CharacterId == 1);

        Assert.AreEqual((expectedLevel, expectedStars), (dbProfile.Level, dbProfile.LevelXP));
        Assert.AreEqual((expectedLevel, granted ? expectedPercent : 0), (profile.Rank, profile.RankPercent));
        Assert.AreEqual((zone.Resources.RankLevels.GetTotalStars(expectedLevel) + expectedStars, 0), (profile.StarsAvailable, profile.StarsEarned));
        Assert.AreEqual(1, saved.Profiles.Single(x => x.CharacterId == 2).Level);
    }

    private sealed class CountingFactory(Factory factory) : IDbContextFactory<DatabaseContext>
    {
        private int _uses;

        public int Uses => Volatile.Read(ref _uses);
        public bool Fails { get; set; }

        public DatabaseContext CreateDbContext()
        {
            Interlocked.Increment(ref _uses);

            return Fails ? throw new InvalidOperationException("The database is away.") : factory.CreateDbContext();
        }
    }

    [TestMethod]
    public void Experience_IsSavedInTheBackground_AndKeptWhenASaveFails()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        var factory = CreateDatabase(connection);

        using (var dbContext = factory.CreateDbContext())
        {
            dbContext.Profiles.Add(new DbProfile { Id = 12, CharacterId = 1, Level = 1 });
            dbContext.SaveChanges();
        }

        using var zone = TestZone.Create();
        Assert.IsTrue(zone.Resources.RankLevels.Load(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../Resources/RankLevels.json"))));

        var player = new Player(zone, new OfflineConnection(), zone.Resources, null!) { Guid = GuidHelper.GetPlayerGuid(1), CharacterId = 1 };
        player.Profiles.Add(new ClientPcProfile { Id = 12, Rank = 1 });

        var counting = new CountingFactory(factory) { Fails = true };
        var rewardManager = new RewardManager(NullLogger<RewardManager>.Instance, zone.Resources, counting) { ExperienceSaveDelay = TimeSpan.FromMilliseconds(300) };

        for (var i = 0; i < 50; i++)
            Assert.IsTrue(rewardManager.TryGrantExperience(player, 12, 2));

        Assert.IsTrue(counting.Uses <= 1, "Stars do not each cost a save.");
        Assert.IsTrue(SpinWait.SpinUntil(() => counting.Uses >= 1, TimeSpan.FromSeconds(10)));

        counting.Fails = false;
        Assert.IsTrue(SpinWait.SpinUntil(() => !IsScheduled(player), TimeSpan.FromSeconds(10)));
        Assert.AreEqual(100, GetSavedStars(factory));

        Assert.IsTrue(rewardManager.TryGrantExperience(player, 12, 5));
        Assert.IsTrue(SpinWait.SpinUntil(() => !IsScheduled(player), TimeSpan.FromSeconds(10)));
        Assert.AreEqual(105, GetSavedStars(factory));
    }

    private static bool IsScheduled(Player player)
    {
        lock (player.Experience.Lock)
            return player.Experience.IsSaveScheduled;
    }

    private static int GetSavedStars(Factory factory)
    {
        using var dbContext = factory.CreateDbContext();
        return dbContext.Profiles.Single(profile => profile.CharacterId == 1).LevelXP;
    }

    [TestMethod]
    [DataRow(1, 50, 16)]
    [DataRow(1, 202, 67)]
    [DataRow(1, 234, 78)]
    [DataRow(4, 1400, 40)]
    [DataRow(5, 1795, 13)]
    [DataRow(12, 9900, 66)]
    [DataRow(13, 10532, 8)]
    [DataRow(16, 16033, 15)]
    [DataRow(16, 16625, 44)]
    [DataRow(20, 24700, 0)]
    public void RankLevels_MatchTheRetailCaptures(int level, int totalStars, int expectedPercent)
    {
        using var zone = TestZone.Create();
        Assert.IsTrue(zone.Resources.RankLevels.Load(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../Resources/RankLevels.json"))));

        Assert.AreEqual(expectedPercent, zone.Resources.RankLevels.GetRankPercent(level, totalStars - zone.Resources.RankLevels.GetTotalStars(level)));
    }

    [TestMethod]
    [DataRow(4, 15118)]
    [DataRow(10, 15118)]
    [DataRow(20, 15117)]
    public void LevelUpEffect_GrowsWithTheLevel(int rank, int expected) =>
        Assert.AreEqual(expected, Player.GetLevelUpCompositeEffect(rank, 20));
}
