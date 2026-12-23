using System.Net;
using System.Net.Http;
using System.Text.Json;

namespace Blackbox.Core;

/// <param name="Last">When an offline friend was last on, in Unix seconds; 0 if not known.</param>
public sealed record Friend(string Name, bool Online, string Game, long Last = 0, string Via = "", long Since = 0, string Status = "");
/// <param name="Pictures">Which version of their picture each person has; no entry means no picture.</param>
/// <param name="Mine">The version of your own picture, 0 for none.</param>
public sealed record FriendList(List<Friend> Friends, List<string> Incoming, List<string> Outgoing, Dictionary<string, long>? Pictures = null, long Mine = 0, List<Gift>? Gifts = null, List<Unread>? Unread = null, List<string>? Blocked = null, string? Support = null, List<string>? Supporters = null, List<Group>? Groups = null, Dictionary<string, List<BadgeTag>>? Badges = null);

/// <param name="Calling">Who is in this group's call right now.</param>
/// <param name="From">Who sent the newest unread message.</param>
public sealed record Group(long Id, string Name, List<string> Members, List<string> Calling, int Unread = 0, long LastId = 0, string From = "", string Text = "");

public sealed record RoomCall(long Id, long Group, string Name, string From);

/// <summary>Messages from one friend that have not been opened.</summary>
public sealed record Unread(string From, int Count, long Id, string Text);

public sealed record Message(long Id, bool Mine, string Text, long At, string From = "");

public sealed record IncomingCall(long Id, string From, RoomCall? Room = null);

/// <summary>A controller profile a friend has sent.</summary>
public sealed record Gift(long Id, string From, string Label);

public static partial class Account
{
    private sealed record Stored(string Data);

    /// <summary>Sets your picture to a small JPEG, or removes it when null.</summary>
    public static Task<FriendList> SetPicture(byte[]? jpeg) => FriendCall("/avatar", new { data = jpeg == null ? "" : Convert.ToBase64String(jpeg) });

    /// <returns>Null when they have no picture.</returns>
    public static async Task<byte[]?> Picture(string name)
    {
        var (status, text) = await Call(HttpMethod.Get, "/avatar?name=" + Uri.EscapeDataString(name), null, Load()?.Token);
        return status == HttpStatusCode.OK ? Convert.FromBase64String(JsonSerializer.Deserialize<Stored>(text, Json)!.Data) : null;
    }

    public static async Task SaveProfiles(string json)
    {
        var (status, text) = await Call(HttpMethod.Post, "/sync", new { data = json }, Load()?.Token);
        if (status != HttpStatusCode.OK) throw new AccountProblem(Problem(text));
    }

    /// <returns>Null when nothing has been saved.</returns>
    public static async Task<string?> LoadProfiles()
    {
        var (status, text) = await Call(HttpMethod.Get, "/sync", null, Load()?.Token);
        if (status == HttpStatusCode.NotFound) return null;
        return status == HttpStatusCode.OK ? JsonSerializer.Deserialize<Stored>(text, Json)!.Data : throw new AccountProblem(Problem(text));
    }

    public static async Task SendProfile(string to, string label, string json)
    {
        var (status, text) = await Call(HttpMethod.Post, "/gift", new { to, label, data = json }, Load()?.Token);
        if (status != HttpStatusCode.OK) throw new AccountProblem(Problem(text));
    }

    public static async Task<string?> OpenGift(long id)
    {
        var (status, text) = await Call(HttpMethod.Get, "/gift?id=" + id, null, Load()?.Token);
        return status == HttpStatusCode.OK ? JsonSerializer.Deserialize<Stored>(text, Json)!.Data : null;
    }

    private sealed record MadeMedia(long Id);

    /// <summary>Sends a picture (a small JPEG) to a friend, or to a group when <paramref name="group"/> is set. Returns its id.</summary>
    public static async Task<long> SendMedia(string to, long group, byte[] jpeg)
    {
        var (status, text) = await Call(HttpMethod.Post, "/media", new { to, group, data = Convert.ToBase64String(jpeg) }, Load()?.Token);
        if (status != HttpStatusCode.OK) throw new AccountProblem(Problem(text));
        return JsonSerializer.Deserialize<MadeMedia>(text, Json)!.Id;
    }

    public static async Task<byte[]?> OpenMedia(long id)
    {
        var (status, text) = await Call(HttpMethod.Get, "/media?id=" + id, null, Load()?.Token);
        return status == HttpStatusCode.OK ? Convert.FromBase64String(JsonSerializer.Deserialize<Stored>(text, Json)!.Data) : null;
    }

    public static Task CloseGift(long id) => Call(HttpMethod.Post, "/gift/done", new { id }, Load()?.Token);

    private sealed record Conversation(List<Message> Messages);

    public static async Task SendMessage(string to, string text)
    {
        var (status, body) = await Call(HttpMethod.Post, "/message", new { to, text }, Load()?.Token);
        if (status != HttpStatusCode.OK) throw new AccountProblem(Problem(body));
    }

    public static async Task<List<Message>> Messages(string with, long after)
    {
        var (status, body) = await Call(HttpMethod.Get, $"/messages?with={Uri.EscapeDataString(with)}&after={after}", null, Load()?.Token);
        return status == HttpStatusCode.OK ? JsonSerializer.Deserialize<Conversation>(body, Json)!.Messages : throw new AccountProblem(Problem(body));
    }

    private sealed record Ticket(string ticket);

    private static async Task<string> CallTicket(string path, object body)
    {
        var (status, text) = await Call(HttpMethod.Post, path, body, Load()?.Token);
        return status == HttpStatusCode.OK ? JsonSerializer.Deserialize<Ticket>(text, Json)!.ticket : throw new AccountProblem(Problem(text));
    }

    public static Task<string> StartCall(string to) => CallTicket("/call/start", new { to });
    public static Task<string> AnswerCall(long id) => CallTicket("/call/answer", new { id });
    public static Task DeclineCall(long id) => Call(HttpMethod.Post, "/call/decline", new { id }, Load()?.Token);

    /// <returns>Null when no one is calling.</returns>
    public static async Task<IncomingCall?> Ringing()
    {
        var (status, text) = await Call(HttpMethod.Get, "/ring", null, Load()?.Token);
        if (status != HttpStatusCode.OK) return null;
        var call = JsonSerializer.Deserialize<IncomingCall>(text, Json)!;
        return call.Id > 0 || call.Room != null ? call : null;
    }

    public static async Task CreateGroup(string name, IEnumerable<string> members) => await GroupPost("/group/create", new { name, members });
    public static Task AddToGroup(long id, string name) => GroupPost("/group/add", new { id, name });
    public static Task LeaveGroup(long id) => GroupPost("/group/leave", new { id });
    /// <summary>Lets the other people in a chat know you are typing, in your own words ("yapping", "babbling"...).</summary>
    public static Task Typing(string to, long group, string verb) => GroupPost("/typing", new { to, group, verb });
    /// <summary>Erases one of your own messages for everyone (the other side is told separately).</summary>
    public static Task DeleteMessage(long id, long group) => GroupPost("/message/delete", new { id, group });
    public static Task SendGroupMessage(long id, string text) => GroupPost("/group/message", new { id, text });
    public static Task<string> JoinGroupCall(long id) => CallTicket("/group/call", new { id });

    public static async Task<List<Message>> GroupMessages(long id, long after)
    {
        var (status, body) = await Call(HttpMethod.Get, $"/group/messages?id={id}&after={after}", null, Load()?.Token);
        return status == HttpStatusCode.OK ? JsonSerializer.Deserialize<Conversation>(body, Json)!.Messages : throw new AccountProblem(Problem(body));
    }

    private static async Task GroupPost(string path, object body)
    {
        var (status, text) = await Call(HttpMethod.Post, path, body, Load()?.Token);
        if (status != HttpStatusCode.OK) throw new AccountProblem(Problem(text));
    }

    public static Task<FriendList> ReportPerson(string name, string reason) => FriendCall("/friends/report", new { name, reason });

    /// <summary>The sign-in the live connection uses; null when signed out.</summary>
    public static string? Token => Load()?.Token;

    private static async Task<FriendList> FriendCall(string path, object body)
    {
        var (status, text) = await Call(HttpMethod.Post, path, body, Load()?.Token);
        return status == HttpStatusCode.OK ? JsonSerializer.Deserialize<FriendList>(text, Json)! : throw new AccountProblem(Problem(text));
    }

    /// <summary>Says this person is here, and what they play (empty to say nothing), and gets the friends list.</summary>
    public static Task<FriendList> Presence(string game, string via = "", bool fresh = false, string status = "") => FriendCall("/presence", new { game, via, fresh, status });

    /// <param name="action">request, accept or remove.</param>
    public static Task<FriendList> FriendAction(string action, string name) => FriendCall("/friends/" + action, new { name });
}

/// <summary>Works out what is worth telling the person between one friends list and the next.</summary>
public sealed class FriendNews
{
    private Dictionary<string, string>? _games;
    private HashSet<string> _asked = [];

    /// <summary>Who has asked to be your friend since the list before this one.</summary>
    public List<string> NewRequests { get; private set; } = [];

    /// <returns>Games friends have started.</returns>
    public List<string> Update(FriendList list)
    {
        var news = new List<string>();
        foreach (var friend in list.Friends)
            // the first list after opening only sets the starting point, so opening the app isn't a burst of pop-ups
            if (friend.Game.Length > 0 && _games != null && _games.GetValueOrDefault(friend.Name, "") != friend.Game
                // only a game just opened: not one that was already going when they or you came online
                && DateTimeOffset.UtcNow.ToUnixTimeSeconds() - friend.Since < 180)
                news.Add($"{friend.Name} is playing {friend.Game}" + (friend.Via.Length > 0 ? " on " + friend.Via : ""));
        NewRequests = list.Incoming.Where(n => !_asked.Contains(n)).ToList();
        _games = list.Friends.ToDictionary(f => f.Name, f => f.Game);
        _asked = [.. list.Incoming];
        return news;
    }
}
