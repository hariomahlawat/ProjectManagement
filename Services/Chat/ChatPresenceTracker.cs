using System;
using System.Collections.Generic;
using System.Linq;

namespace ProjectManagement.Services.Chat;

public enum ChatPresence
{
    Offline,
    Away,
    Online,
}

/// <summary>
/// In-memory online status, per browser tab (SignalR connection). A user is online while any
/// tab is active, away while every open tab reports the person idle, and offline with no tab
/// open. A person whose last tab has just closed keeps their status for a short while
/// (<see cref="DisconnectWithGrace"/>): opening another PRISM page closes one connection and
/// opens the next, and nobody should see that as going offline. Held per process, which matches the single-server LAN deployment; running several app
/// servers would need a shared store (and a SignalR backplane) instead.
/// </summary>
public sealed class ChatPresenceTracker
{
    // userId -> (connectionId -> away)
    private readonly Dictionary<string, Dictionary<string, bool>> _users = new(StringComparer.Ordinal);
    // People whose last tab closed moments ago: the status still shown, and which closing it was.
    private readonly Dictionary<string, (ChatPresence Status, long Ticket)> _leaving = new(StringComparer.Ordinal);
    private long _lastTicket;
    private readonly object _gate = new();

    /// <returns>The user's status before and after, so callers broadcast only real changes.</returns>
    public (ChatPresence Before, ChatPresence After) Connect(string userId, string connectionId)
        => Change(userId, connections => connections[connectionId] = false);

    public (ChatPresence Before, ChatPresence After) SetAway(string userId, string connectionId, bool away)
        => Change(userId, connections =>
        {
            // Only a connection that is still registered can report; a late call after
            // disconnect must not bring the user back.
            if (connections.ContainsKey(connectionId))
            {
                connections[connectionId] = away;
            }
        });

    public (ChatPresence Before, ChatPresence After) Disconnect(string userId, string connectionId)
        => Change(userId, connections => connections.Remove(connectionId));

    /// <summary>
    /// As <see cref="Disconnect"/>, but when this was the person's last tab they keep the status
    /// they had and a ticket is returned: the caller waits, then calls <see cref="Expire"/> with
    /// it, which takes them offline only if they have not come back meanwhile.
    /// </summary>
    public ((ChatPresence Before, ChatPresence After) Change, long? Ticket) DisconnectWithGrace(string userId, string connectionId)
    {
        lock (_gate)
        {
            var before = StatusLocked(userId);
            if (_users.TryGetValue(userId, out var connections) && connections.Remove(connectionId) && connections.Count == 0)
            {
                _users.Remove(userId);
                if (before != ChatPresence.Offline)
                {
                    var ticket = ++_lastTicket;
                    _leaving[userId] = (before, ticket);
                    return ((before, before), ticket);
                }
            }

            return ((before, StatusLocked(userId)), null);
        }
    }

    /// <summary>The wait after <see cref="DisconnectWithGrace"/> is over: offline, unless they are back.</summary>
    public (ChatPresence Before, ChatPresence After) Expire(string userId, long ticket)
    {
        lock (_gate)
        {
            var before = StatusLocked(userId);
            if (_leaving.TryGetValue(userId, out var leaving) && leaving.Ticket == ticket)
            {
                _leaving.Remove(userId);
            }

            return (before, StatusLocked(userId));
        }
    }

    public ChatPresence StatusOf(string userId)
    {
        lock (_gate)
        {
            return StatusLocked(userId);
        }
    }

    private ChatPresence StatusLocked(string userId)
    {
        if (_users.TryGetValue(userId, out var connections) && connections.Count > 0)
        {
            return Evaluate(connections);
        }

        return _leaving.TryGetValue(userId, out var leaving) ? leaving.Status : ChatPresence.Offline;
    }

    public bool IsOnline(string userId) => StatusOf(userId) != ChatPresence.Offline;

    /// <summary>Everyone with an open tab, with their status.</summary>
    public IReadOnlyDictionary<string, ChatPresence> Snapshot()
    {
        lock (_gate)
        {
            var snapshot = _users.ToDictionary(pair => pair.Key, pair => Evaluate(pair.Value), StringComparer.Ordinal);
            foreach (var (userId, leaving) in _leaving)
            {
                snapshot.TryAdd(userId, leaving.Status);
            }

            return snapshot;
        }
    }

    private (ChatPresence Before, ChatPresence After) Change(string userId, Action<Dictionary<string, bool>> mutate)
    {
        lock (_gate)
        {
            if (!_users.TryGetValue(userId, out var connections))
            {
                connections = new Dictionary<string, bool>(StringComparer.Ordinal);
                _users[userId] = connections;
            }

            var before = connections.Count > 0 ? Evaluate(connections) : StatusLocked(userId);
            mutate(connections);
            if (connections.Count == 0)
            {
                _users.Remove(userId);
            }
            else
            {
                // Back (or still here): the wait for them to return is over.
                _leaving.Remove(userId);
            }

            return (before, StatusLocked(userId));
        }
    }

    private static ChatPresence Evaluate(Dictionary<string, bool>? connections)
    {
        if (connections is null || connections.Count == 0)
        {
            return ChatPresence.Offline;
        }

        return connections.Values.All(away => away) ? ChatPresence.Away : ChatPresence.Online;
    }
}
