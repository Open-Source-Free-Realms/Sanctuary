using System.Linq;

using Sanctuary.Database;

namespace Sanctuary.Game.Helpers;

public static class CharacterHelper
{
    // More than any player should own; loading or deleting far more than this freezes the server.
    private const int MaxLoadedPets = 5_000;
    private const int MaxLoadedItems = 30_000;

    public static bool IsTooLarge(DatabaseContext dbContext, ulong characterId)
    {
        return dbContext.Pets.Where(x => x.CharacterId == characterId).OrderBy(x => x.Id).Skip(MaxLoadedPets).Any()
            || dbContext.Items.Where(x => x.CharacterId == characterId).OrderBy(x => x.Id).Skip(MaxLoadedItems).Any();
    }
}
