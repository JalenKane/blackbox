using System.Text.Json;

namespace Blackbox.Core.Streaming;

/// <summary>A gift as received. Streak gifts arrive several times with a growing Count until Ended.</summary>
public sealed record GiftEvent(string Provider, string Gift, string Sender, int Count, string Id = "", string Streak = "", bool Streakable = false, bool Ended = true);

public sealed record Entry(DateTime At, string Text, bool Problem = false);

/// <summary>All counter changes go through here, from keys, buttons, gifts and webhooks. Safe to call from any thread.</summary>
public sealed class StreamEngine
{
    private readonly object _lock = new();
    private readonly string _file;
    private readonly HashSet<string> _seen = [];
    private readonly Queue<string> _order = new();
    private readonly Dictionary<string, (int Count, DateTime At)> _streaks = [];
    private readonly List<Entry> _actions = [], _gifts = [];

    public StreamData Data { get; private set; }
    public event Action? Changed;
    /// <summary>A counter just reached its target.</summary>
    public event Action<string>? Completed;

    public StreamEngine(string? file = null)
    {
        _file = file ?? Path.Combine(AppPaths.Data, "stream.json");
        Data = Load(_file);
        Repair(Data);
        (Data.Connections.TikFinity, Data.Connections.Socket, Data.Connections.Webhook) = (false, false, false);
        foreach (var rule in Data.Profiles.SelectMany(p => p.Rules)) rule.Action = "subtract";
    }

    private static StreamData Load(string file)
    {
        try { return File.Exists(file) ? JsonSerializer.Deserialize<StreamData>(File.ReadAllText(file)) ?? new() : new(); }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            Log.Warn("Stream settings could not be read: " + e.Message);
            // keep the damaged file for the person, rather than writing over it
            try { File.Copy(file, file + ".damaged", true); } catch (IOException) { }
            return new();
        }
    }

    private static void Repair(StreamData data)
    {
        if (data.Profiles.Count == 0) data.Profiles.Add(new StreamProfile());
        foreach (var profile in data.Profiles)
        {
            if (profile.Layouts.Count == 0) profile.Layouts.Add(new Layout());
            if (profile.Layouts.All(l => l.Id != profile.LayoutId)) profile.LayoutId = profile.Layouts[0].Id;
            foreach (var style in profile.Counters.Select(c => c.Style).Append(profile.Style))
                if (style is { Look: "" }) style.AsText();
            // one simple look for every counter; older per-counter designs are dropped
            profile.Style.Look = "text";
            foreach (var layout in profile.Layouts) layout.Background = "transparent";
            foreach (var counter in profile.Counters)
            {
                counter.Style = null;
                if (counter.After == null) (counter.Before, counter.After) = ("", counter.Name);
            }
        }
        if (data.Profiles.All(p => p.Id != data.ProfileId)) data.ProfileId = data.Profiles[0].Id;
        data.Port = data.Port is >= 1024 and <= 65535 ? data.Port : 8787;
    }

    /// <summary>Reads several things as one consistent picture.</summary>
    public T Under<T>(Func<T> read) { lock (_lock) return read(); }

    public StreamProfile Profile { get { lock (_lock) return Data.Profiles.First(p => p.Id == Data.ProfileId); } }
    public Layout Layout { get { var p = Profile; return p.Layouts.First(l => l.Id == p.LayoutId); } }
    public List<Entry> RecentActions { get { lock (_lock) return [.. _actions]; } }
    public List<Entry> RecentGifts { get { lock (_lock) return [.. _gifts]; } }

    /// <summary>Makes a change to the settings, saves and tells everyone.</summary>
    public void Edit(Action<StreamData> change)
    {
        lock (_lock)
        {
            change(Data);
            Repair(Data);
            Save();
        }
        Changed?.Invoke();
    }

    private void Save()
    {
        try
        {
            var temporary = _file + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(Data, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temporary, _file, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Warn("Stream settings not saved: " + e.Message); }
    }

    private static void Note(List<Entry> list, string text, bool problem = false)
    {
        list.Insert(0, new Entry(DateTime.Now, text, problem));
        if (list.Count > 60) list.RemoveAt(list.Count - 1);
    }

    public void Problem(string text)
    {
        lock (_lock) Note(_actions, text, true);
        Changed?.Invoke();
    }

    /// <param name="action">add, subtract, reset or set.</param>
    /// <returns>False if there is no such counter or action.</returns>
    public bool Apply(string counterId, string action, int amount, string source)
    {
        var finished = false;
        lock (_lock)
        {
            var counter = Profile.Counters.FirstOrDefault(c => c.Id == counterId || c.Name.Equals(counterId, StringComparison.OrdinalIgnoreCase));
            if (counter == null) return false;
            var before = counter.Value;
            long next = action switch
            {
                "add" => (long)before + amount,
                "subtract" => (long)before - amount,
                "reset" => 0,
                "set" => amount,
                _ => long.MinValue
            };
            if (next == long.MinValue) return false;
            counter.Value = (int)Math.Clamp(next, -999_999, 999_999);
            finished = counter.Target > 0 && before < counter.Target && counter.Value >= counter.Target;
            Note(_actions, $"{counter.Name}: {before} → {counter.Value}  ({source})");
            Save();
            counterId = counter.Id;
        }
        Changed?.Invoke();
        if (finished) Completed?.Invoke(counterId);
        return true;
    }

    /// <summary>How many of this event are new: repeats of a message and counts already handled give 0.</summary>
    private (int Fresh, int Total) Fresh(GiftEvent gift)
    {
        var now = DateTime.UtcNow;
        var count = Math.Clamp(gift.Count, 1, 100_000);
        // A streak update repeats its message id with a new count, so the count is part of what makes it unique.
        if (gift.Id.Length > 0)
        {
            var key = $"{gift.Provider}|{gift.Id}|{count}|{gift.Ended}";
            if (!_seen.Add(key)) return (0, count);
            _order.Enqueue(key);
            if (_order.Count > 1000) _seen.Remove(_order.Dequeue());
        }
        if (!gift.Streakable) return (count, count);
        var streak = $"{gift.Provider}|{gift.Sender}|{gift.Gift}|{gift.Streak}";
        var before = _streaks.TryGetValue(streak, out var last) && now - last.At < TimeSpan.FromSeconds(60) && count >= last.Count ? last.Count : 0;
        if (gift.Ended) _streaks.Remove(streak);
        else _streaks[streak] = (count, now);
        return (count - before, count);
    }

    /// <summary>Runs the rules for one received gift.</summary>
    /// <returns>How many rules acted.</returns>
    public int Receive(GiftEvent gift)
    {
        List<(Rule Rule, int Times)> due = [];
        lock (_lock)
        {
            var (fresh, total) = Fresh(gift);
            if (fresh <= 0) return 0;
            Note(_gifts, $"{gift.Sender} sent {gift.Gift} ×{fresh}  ({gift.Provider})");
            foreach (var rule in Profile.Rules.Where(r => r.Enabled && (r.Gift.Length == 0 || r.Gift.Trim().Equals(gift.Gift, StringComparison.OrdinalIgnoreCase))))
            {
                var n = Math.Max(1, rule.Quantity);
                var times = rule.When == "atleast" ? (total >= n && total - fresh < n ? 1 : 0) : total / n - (total - fresh) / n;
                if (times > 0) due.Add((rule, times));
            }
        }
        var acted = 0;
        foreach (var (rule, times) in due)
        {
            var amount = rule.Action == "set" ? rule.Amount : (int)Math.Min((long)rule.Amount * times, 999_999);
            if (Apply(rule.CounterId, rule.Action, amount, $"{gift.Gift} from {gift.Sender}")) acted++;
            else Problem($"A rule for {(rule.Gift.Length > 0 ? rule.Gift : "any gift")} points to a counter that no longer exists.");
        }
        if (due.Count == 0) Changed?.Invoke();
        return acted;
    }

    /// <summary>Reads "a.b.0.c" from JSON; empty if it is not there.</summary>
    public static string Read(JsonElement element, string path)
    {
        if (path.Length == 0) return "";
        foreach (var part in path.Split('.'))
        {
            if (element.ValueKind == JsonValueKind.Object && element.TryGetProperty(part, out var child)) element = child;
            else if (element.ValueKind == JsonValueKind.Array && int.TryParse(part, out var i) && i >= 0 && i < element.GetArrayLength()) element = element[i];
            else return "";
        }
        return element.ValueKind switch { JsonValueKind.String => element.GetString()!, JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => element.GetRawText(), _ => "" };
    }

    private static string First(JsonElement e, params string[] paths) => paths.Select(p => Read(e, p)).FirstOrDefault(v => v.Length > 0) ?? "";

    private static string Short(string text) => text.Length <= 60 ? text : text[..60];

    /// <summary>TikFinity's local feed: {"event":"gift","data":{...}} with TikTok-Live-Connector's fields.</summary>
    public static GiftEvent? FromTikFinity(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (Read(root, "event") != "gift") return null;
        var gift = First(root, "data.giftName", "data.giftDetails.giftName", "data.extendedGiftInfo.name", "data.giftId");
        if (gift.Length == 0) return null;
        var type = First(root, "data.giftType", "data.giftDetails.giftType");
        var ended = First(root, "data.repeatEnd") is not ("false" or "0");
        _ = int.TryParse(First(root, "data.repeatCount"), out var count);
        return new GiftEvent("TikFinity", Short(gift), Short(First(root, "data.uniqueId", "data.nickname", "data.user.uniqueId")), Math.Max(1, count),
            First(root, "data.msgId"), First(root, "data.groupId"), type == "1", ended);
    }

    /// <returns>Null if this message is not the kind the mapping asks for.</returns>
    public static GiftEvent? FromMapping(string provider, JsonElement root, Mapping map)
    {
        if (map.TypePath.Length > 0 && map.TypeValue.Length > 0 && !Read(root, map.TypePath).Equals(map.TypeValue, StringComparison.OrdinalIgnoreCase)) return null;
        var gift = Read(root, map.Gift);
        if (gift.Length == 0) return null;
        _ = int.TryParse(Read(root, map.Count), out var count);
        var sender = Read(root, map.Sender);
        return new GiftEvent(provider, Short(gift), sender.Length > 0 ? Short(sender) : "someone", Math.Max(1, count), Short(Read(root, map.Id)));
    }

    /// <summary>A webhook or socket message: either a direct {"counter","action","amount"} command or a gift.</summary>
    public (bool Ok, string Message) Incoming(string provider, string json, Mapping map)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            var (counter, action) = (Read(root, "counter"), Read(root, "action"));
            if (counter.Length > 0 && action.Length > 0)
            {
                if (!action.Equals("subtract", StringComparison.OrdinalIgnoreCase)) return (false, "Calls can only subtract.");
                _ = int.TryParse(Read(root, "amount"), out var amount);
                return Apply(counter, action.ToLowerInvariant(), amount == 0 && action != "set" ? 1 : amount, provider)
                    ? (true, "done") : (false, "No such counter or action.");
            }
            if (FromMapping(provider, root, map) is not { } gift) return (false, "The message has no gift in the places the mapping points to.");
            return (true, $"{Receive(gift)} rule(s) ran");
        }
        catch (JsonException) { return (false, "That is not valid JSON."); }
    }
}
