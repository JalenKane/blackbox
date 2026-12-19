namespace Blackbox.Core.Streaming;

public sealed class Key
{
    public uint Modifiers { get; set; }
    public uint Code { get; set; }
    public bool Enabled { get; set; } = true;
}

public sealed class CounterStyle
{
    public string Background { get; set; } = "#11141C";
    public string Text { get; set; } = "#8A92A6";
    public string Title { get; set; } = "#C9D0E3";
    public string Number { get; set; } = "#FFFFFF";
    public string Target { get; set; } = "#8A92A6";
    public string Bar { get; set; } = "#8B7CFF";
    public string Border { get; set; } = "#2C354C";
    public string Glow { get; set; } = "#8B7CFF";
    public string Font { get; set; } = "Segoe UI Variable Display";
    public double Size { get; set; } = 48;
    public int Weight { get; set; } = 700;
    public double Spacing { get; set; } = 2;
    public double Radius { get; set; } = 18;
    public double BorderWidth { get; set; } = 1;
    public double Opacity { get; set; } = 0.92;
    public double Shadow { get; set; } = 0.5;
    public double GlowStrength { get; set; }
    public string Animation { get; set; } = "pop"; // pop, slide, flash, none
    public bool ShowBar { get; set; } = true;
    /// <summary>"text": one outlined line over the video. "card": a panel with a progress bar. Empty until first used.</summary>
    public string Look { get; set; } = "";
    public string Pill { get; set; } = "#4A4A4A";
    public bool Outline { get; set; }

    /// <summary>The plain stream-text look.</summary>
    public CounterStyle AsText()
    {
        (Look, Font, Size, Weight, Spacing) = ("text", "Arial Black", 56, 900, 1);
        return this;
    }

    public CounterStyle Copy() => (CounterStyle)MemberwiseClone();

    public static readonly (string Name, CounterStyle Style)[] Presets =
    [
        ("Stream text", new CounterStyle().AsText()),
        ("Clean", new() { Look = "card" }),
        ("Minimal", new() { Look = "card", Opacity = 0, Shadow = 0, BorderWidth = 0, ShowBar = false, Title = "#FFFFFF", Target = "#C9D0E3", Weight = 600 }),
        ("Competitive", new() { Look = "card", Background = "#0B0D12", Border = "#FF4D5E", Bar = "#FF4D5E", Glow = "#FF4D5E", Font = "Bahnschrift", Radius = 4, BorderWidth = 2, Spacing = 4 }),
        ("Neon", new() { Look = "card", Background = "#0A0616", Border = "#21E6FF", Bar = "#FF3DF2", Number = "#FFFFFF", Title = "#21E6FF", Glow = "#21E6FF", GlowStrength = 0.8, BorderWidth = 2, Font = "Bahnschrift" })
    ];
}

public sealed class Counter
{
    public string Id { get; set; } = Ids.New();
    public string Name { get; set; } = "Counter";
    /// <summary>Small text shown above the counter, for example what a gift or like goal does.</summary>
    public string Note { get; set; } = "";
    /// <summary>The words around the numbers. Null until a counter from before these existed is loaded.</summary>
    public string? Before { get; set; }
    public string Between { get; set; } = "/";
    public string? After { get; set; }

    /// <summary>The counter as it reads on stream.</summary>
    public string Sentence() => string.Join(" ", new[] { Before, Value.ToString(), Target > 0 ? $"{Between} {Target}" : "", After }.Where(p => !string.IsNullOrWhiteSpace(p)));

    /// <summary>The name used in gift rules and webhooks follows the words.</summary>
    public void Rename()
    {
        var words = $"{Before} {After}".Trim();
        Name = words.Length > 0 ? words : "Counter";
    }
    public int Value { get; set; }
    public int Target { get; set; } = 10;
    public int Step { get; set; } = 1;
    public Key Add { get; set; } = new();
    public Key Subtract { get; set; } = new();
    public Key Reset { get; set; } = new();
    public string Completion { get; set; } = "confetti"; // none, pulse, confetti, flash, shake
    public bool Visible { get; set; } = true;
    /// <summary>Null means the profile's style.</summary>
    public CounterStyle? Style { get; set; }
}

public sealed class Position
{
    public double X { get; set; }
    public double Y { get; set; }
    public double Scale { get; set; } = 1;
}

public sealed class Layout
{
    public string Id { get; set; } = Ids.New();
    public string Name { get; set; } = "Main";
    public string Direction { get; set; } = "vertical"; // vertical, horizontal, grid, free
    public int Columns { get; set; } = 2;
    public string Align { get; set; } = "center"; // left, center, right: text inside each counter
    public string Anchor { get; set; } = "top-left";
    public double Margin { get; set; } = 32;
    public double Gap { get; set; } = 14;
    public int Width { get; set; } = 1080;
    public int Height { get; set; } = 1920;
    public double Scale { get; set; } = 1;
    public string Background { get; set; } = "transparent"; // transparent, color, media, animated
    public string Color { get; set; } = "#101322";
    public string File { get; set; } = "";
    public Dictionary<string, Position> Positions { get; set; } = [];
}

public sealed class Rule
{
    public string Id { get; set; } = Ids.New();
    public bool Enabled { get; set; } = true;
    /// <summary>Empty means any gift.</summary>
    public string Gift { get; set; } = "";
    /// <summary>"every": each time another Quantity gifts arrive. "atleast": once, when a streak reaches Quantity.</summary>
    public string When { get; set; } = "every";
    public int Quantity { get; set; } = 1;
    public string Action { get; set; } = "add"; // add, subtract, reset, set
    public string CounterId { get; set; } = "";
    public int Amount { get; set; } = 1;
}

public sealed class StreamProfile
{
    public string Id { get; set; } = Ids.New();
    public string Name { get; set; } = "My stream";
    public List<Counter> Counters { get; set; } = [];
    public CounterStyle Style { get; set; } = new();
    public List<Layout> Layouts { get; set; } = [new()];
    public string LayoutId { get; set; } = "";
    public List<Rule> Rules { get; set; } = [];
}

/// <summary>Where each piece of information sits in a custom provider's JSON, as dot paths.</summary>
public sealed class Mapping
{
    public string TypePath { get; set; } = "event";
    public string TypeValue { get; set; } = "gift";
    public string Gift { get; set; } = "data.giftName";
    public string Sender { get; set; } = "data.uniqueId";
    public string Count { get; set; } = "data.repeatCount";
    public string Id { get; set; } = "data.msgId";
}

public sealed class Connections
{
    public bool TikFinity { get; set; }
    public string TikFinityUrl { get; set; } = "ws://localhost:21213/";
    public bool Socket { get; set; }
    public string SocketUrl { get; set; } = "ws://localhost:8080/";
    public Mapping SocketMapping { get; set; } = new();
    public bool Webhook { get; set; }
    public string WebhookToken { get; set; } = Ids.Secret();
    public string WebhookMethod { get; set; } = "POST";
    public string HeaderName { get; set; } = "";
    public string HeaderValue { get; set; } = "";
    public Mapping WebhookMapping { get; set; } = new() { Gift = "gift", Sender = "user", Count = "count", Id = "id" };
}

public sealed class StreamData
{
    public List<StreamProfile> Profiles { get; set; } = [];
    public string ProfileId { get; set; } = "";
    public int Port { get; set; } = 8787;
    public bool AutoStart { get; set; }
    public bool Hotkeys { get; set; } = true;
    public Key ToggleHotkeys { get; set; } = new();
    public Connections Connections { get; set; } = new();
}

public static class Ids
{
    public static string New() => Guid.NewGuid().ToString("N")[..10];
    public static string Secret() => Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
}
