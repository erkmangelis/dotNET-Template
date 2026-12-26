using System.ComponentModel.DataAnnotations;

namespace MyProject.Server.Transport.Udp;

/// <summary>The UDP listener, bound from the <c>Udp</c> section. WebSocket keeps working beside it.</summary>
internal sealed class UdpOptions
{
    public const string SectionName = "Udp";

    /// <summary>The UDP port. 0 picks a free one (tests do).</summary>
    [Range(0, 65_535)]
    public int Port { get; set; } = 5091;

    /// <summary>
    /// What a client must send to connect, so stray traffic and other games' clients are turned away
    /// before a session starts. Not a secret: it ships in every client. Change it when the protocol changes.
    /// </summary>
    [Required]
    public string ConnectionKey { get; set; } = "ek-app-slug/1";

    /// <summary>A client that sends nothing (not even LiteNetLib's own pings) for this long is dropped and may resume.</summary>
    [Range(1, 120)]
    public int DisconnectTimeoutSeconds { get; set; } = 10;
}
