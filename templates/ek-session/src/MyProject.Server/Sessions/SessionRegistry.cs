using System.Collections.Concurrent;
using System.Security.Cryptography;
using Microsoft.Extensions.Options;

namespace MyProject.Server.Sessions;

/// <summary>Every live session, found by its secret token when a client resumes.</summary>
internal sealed class SessionRegistry(IOptions<ServerOptions> options, ServerMetrics metrics, TimeProvider time)
{
    private readonly ConcurrentDictionary<string, Session> _byToken = new(StringComparer.Ordinal);
    private readonly Lock _creating = new();

    public int Count => _byToken.Count;

    public IEnumerable<Session> All => _byToken.Values;

    /// <summary>Sessions with a live connection: the people online on this server.</summary>
    public int ConnectedCount => _byToken.Values.Count(session => session.IsConnected);

    /// <summary>
    /// The session for a hello: the one its resume token names, if it is still there, or a new one.
    /// Null when the server already holds <c>Server:MaxSessions</c>. The caller attaches the connection.
    /// A resume token only works for the user it was given to.
    /// </summary>
    public (Session Session, bool Resumed)? Find(Hello hello, string name, int version, IMessageCodec codec, string? userId = null)
    {
        if (hello.Resume is { } resume && _byToken.TryGetValue(resume.Token, out var existing) && !existing.HasExpired() && existing.UserId == userId)
        {
            metrics.SessionResumed();
            return (existing, true);
        }

        lock (_creating)
        {
            if (_byToken.Count >= options.Value.MaxSessions)
            {
                return null;
            }

            var session = new Session(NewId(), NewToken(), name, version, options.Value, codec, metrics, time) { UserId = userId };
            _byToken[session.Token] = session;
            return (session, false);
        }
    }

    /// <summary>Ends a session at once, for a client that said goodbye.</summary>
    public bool Remove(Session session) => _byToken.TryRemove(new KeyValuePair<string, Session>(session.Token, session));

    /// <summary>Removes the sessions whose resume time has run out, and returns them so their rooms can be left.</summary>
    public IReadOnlyList<Session> RemoveExpired()
    {
        var expired = new List<Session>();
        foreach (var (token, session) in _byToken)
        {
            if (session.HasExpired() && _byToken.TryRemove(new KeyValuePair<string, Session>(token, session)))
            {
                expired.Add(session);
            }
        }

        return expired;
    }

    // 128 random bits: guessing a live token is hopeless. Base64url, so it is safe in JSON and URLs.
    private static string NewToken() => Base64Url(RandomNumberGenerator.GetBytes(16));

    private static string NewId() => "s_" + Base64Url(RandomNumberGenerator.GetBytes(6));

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
