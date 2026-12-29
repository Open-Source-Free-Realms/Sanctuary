using System.Collections.Generic;
using System.Threading;

namespace Sanctuary.Game;

public sealed class PlayerExperience
{
    public Lock Lock { get; } = new();
    public Lock SaveLock { get; } = new();

    public HashSet<int> UnsavedProfileIds { get; } = [];
    public bool IsSaveScheduled { get; set; }
    public bool IsClosed { get; set; }
}
