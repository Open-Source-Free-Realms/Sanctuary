using System.ComponentModel.DataAnnotations;

namespace Sanctuary.Core.Configuration;

public class ServerOptions
{
    public const string Section = "Server";

    [Required]
    public required int Port { get; set; }

    public required bool UseCompression { get; set; }

    /// <summary>
    /// How many connections one IP address can have at once. Set to 0 for no limit.
    /// </summary>
    [Range(0, int.MaxValue)]
    public int MaxConnectionsPerAddress { get; set; } = 10;
}