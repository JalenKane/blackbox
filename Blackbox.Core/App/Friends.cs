using System.Net;
using System.Net.Http;
using System.Text.Json;

namespace Blackbox.Core;

public sealed record Friend(string Name, bool Online, string Game);
public sealed record FriendList(List<Friend> Friends, List<string> Incoming, List<string> Outgoing);

public static partial class Account
{
    private static async Task<FriendList> FriendCall(string path, object body)
    {
        var (status, text) = await Call(HttpMethod.Post, path, body, Load()?.Token);
        return status == HttpStatusCode.OK ? JsonSerializer.Deserialize<FriendList>(text, Json)! : throw new AccountProblem(Problem(text));
    }

    /// <summary>Says this person is here, and what they play (empty to say nothing), and gets the friends list.</summary>
    public static Task<FriendList> Presence(string game) => FriendCall("/presence", new { game });

    /// <param name="action">request, accept or remove.</param>
    public static Task<FriendList> FriendAction(string action, string name) => FriendCall("/friends/" + action, new { name });
}

/// <summary>Works out what is worth telling the person between one friends list and the next.</summary>
public sealed class FriendNews
{
    private Dictionary<string, string>? _games;
    private HashSet<string> _asked = [];

    public List<string> Update(FriendList list)
    {
        var news = new List<string>();
        foreach (var friend in list.Friends)
            // the first list after opening only sets the starting point, so opening the app isn't a burst of pop-ups
            if (friend.Game.Length > 0 && _games != null && _games.GetValueOrDefault(friend.Name, "") != friend.Game)
                news.Add($"{friend.Name} is playing {friend.Game}");
        foreach (var name in list.Incoming.Where(n => !_asked.Contains(n)))
            news.Add($"{name} wants to be your friend");
        _games = list.Friends.ToDictionary(f => f.Name, f => f.Game);
        _asked = [.. list.Incoming];
        return news;
    }
}
