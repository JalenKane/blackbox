using System.Net;
using System.Net.WebSockets;
using System.Text;
using Blackbox.Core.Streaming;

/// <summary>Counters, gifts, the overlay server and connections, with pretend gifts and feeds.</summary>
public static class StreamTests
{
    public static async Task<int> Run(string folder)
    {
        var failed = 0;
        void Check(string name, bool ok) { Console.WriteLine((ok ? "PASS  " : "FAIL  ") + name); if (!ok) failed++; }
        var file = Path.Combine(folder, "stream.json");
        var engine = new StreamEngine(file);
        var psychos = new Counter { Name = "Psychos", Target = 3 };
        var resets = new Counter { Name = "Flip Resets", Target = 20 };
        var done = new List<string>();
        engine.Completed += done.Add;
        engine.Edit(_ => engine.Profile.Counters.AddRange([psychos, resets]));
        int Value(Counter c) => engine.Profile.Counters.First(x => x.Id == c.Id).Value;

        var words = new Counter { Before = "cycles", Between = "out of", Value = 10, Target = 10, After = "" };
        Check("words go before or after the numbers", words.Sentence() == "cycles 10 out of 10" && new Counter { Before = "", After = "cycles", Value = 10, Target = 10 }.Sentence() == "10 / 10 cycles");
        Check("older counters keep their name after the numbers", engine.Profile.Counters[0] is { After: "Psychos", Before: "" });
        engine.Apply(psychos.Id, "add", 1, "t");
        engine.Apply("psychos", "add", 5, "t");
        engine.Apply(psychos.Id, "subtract", 100, "t");
        Check("counters add, remove and can go below zero", Value(psychos) == -94);
        engine.Apply(psychos.Id, "reset", 0, "t");
        Check("completion fires once on reaching the target", done.Count == 1 && done[0] == psychos.Id);
        engine.Apply(psychos.Id, "set", 2, "t");
        engine.Edit(_ => psychos.Target = 50);
        Check("set and target change", Value(psychos) == 2 && engine.Profile.Counters[0].Target == 50);
        engine.Apply(psychos.Id, "reset", 0, "t");
        Check("reset, and unknown counters are refused", Value(psychos) == 0 && !engine.Apply("nope", "add", 1, "t") && !engine.Apply(psychos.Id, "explode", 1, "t"));

        engine.Edit(_ => engine.Profile.Rules.AddRange([
            new Rule { Gift = "Galaxy", Action = "add", Amount = 5, CounterId = resets.Id },
            new Rule { Gift = "Rose", Action = "add", Amount = 1, CounterId = psychos.Id }]));
        engine.Receive(new GiftEvent("t", "galaxy", "a", 2, "m1"));
        engine.Receive(new GiftEvent("t", "galaxy", "a", 2, "m1"));
        Check("gift rules multiply by quantity and ignore repeats of the same event", Value(resets) == 10);
        GiftEvent Streak(int count, bool ended) => new("t", "Rose", "b", count, "s1", "g1", true, ended);
        foreach (var e in new[] { Streak(1, false), Streak(2, false), Streak(5, false), Streak(5, true) }) engine.Receive(e);
        Check("a gift streak counts each rose once", Value(psychos) == 5);
        engine.Edit(_ => { engine.Profile.Rules.Clear(); engine.Profile.Rules.AddRange([
            new Rule { Gift = "", When = "every", Quantity = 3, Action = "add", Amount = 1, CounterId = resets.Id },
            new Rule { Gift = "Rose", When = "atleast", Quantity = 4, Action = "subtract", Amount = 5, CounterId = psychos.Id },
            new Rule { Gift = "Rose", Enabled = false, Action = "reset", CounterId = resets.Id }]); });
        foreach (var n in new[] { 2, 4, 7 }) engine.Receive(new GiftEvent("t", "Rose", "c", n, "", "x", true, n == 7));
        Check("every N and at least N rules, disabled rules skipped", Value(resets) == 12 && Value(psychos) == 0);

        var tik = StreamEngine.FromTikFinity("""{"event":"gift","data":{"giftName":"Rose","uniqueId":"sam","repeatCount":3,"repeatEnd":false,"giftType":1,"msgId":"77","groupId":"9"}}""");
        Check("TikFinity gift message read", tik is { Gift: "Rose", Sender: "sam", Count: 3, Streakable: true, Ended: false, Id: "77" });
        Check("TikFinity other events ignored", StreamEngine.FromTikFinity("""{"event":"like","data":{}}""") == null);

        var reopened = new StreamEngine(file);
        Check("saved rules become remove-only", reopened.Profile.Rules.All(r => r.Action == "subtract"));
        Check("everything survives a restart", reopened.Profile.Counters.Count == 2 && reopened.Profile.Rules.Count == 3 && reopened.Profile.Counters[1].Value == 12);
        engine.Edit(d => { var p = new StreamProfile { Name = "Second" }; d.Profiles.Add(p); d.ProfileId = p.Id; });
        Check("profiles keep their own counters", engine.Profile.Counters.Count == 0 && new StreamEngine(file).Profile.Name == "Second");
        engine.Edit(d => d.ProfileId = d.Profiles[0].Id);
        File.WriteAllText(Path.Combine(folder, "bad.json"), "{nonsense");
        Check("a damaged file is kept aside, not overwritten", new StreamEngine(Path.Combine(folder, "bad.json")).Profile.Counters.Count == 0 && File.Exists(Path.Combine(folder, "bad.json.damaged")));

        // the real server, over real connections
        engine.Edit(d => { d.Port = 8931; d.Connections.Webhook = true; d.Connections.HeaderName = "X-Key"; d.Connections.HeaderValue = "s3cret"; });
        using var server = new OverlayServer(engine);
        Check("overlay server starts", server.Start());
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        var page = await http.GetStringAsync(server.OverlayUrl);
        Check("overlay answers by number and by name", server.OverlayUrl.StartsWith("http://127.0.0.1:") && (await http.GetAsync("http://localhost:8931/overlay")).IsSuccessStatusCode);
        Check("overlay page is transparent and served", page.Contains("background:transparent") && page.Contains("EventSource"));

        async Task<string> Allowed(string origin)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "http://127.0.0.1:8931/state");
            request.Headers.Add("Origin", origin);
            using var response = await http.SendAsync(request);
            return response.Headers.TryGetValues("Access-Control-Allow-Origin", out var v) ? v.First() : "";
        }
        Check("only the STXCORE website may read the overlay", await Allowed("https://stxcore-app.github.io") == "https://stxcore-app.github.io" && await Allowed("https://evil.example") == "");
        using var stream = await http.GetStreamAsync("http://localhost:8931/events");
        using var reader = new StreamReader(stream);
        async Task<string> NextData()
        {
            using var limit = new CancellationTokenSource(5000);
            while (await reader.ReadLineAsync(limit.Token) is { } line) if (line.StartsWith("data: ")) return line;
            return "";
        }
        await NextData();
        engine.Apply(psychos.Id, "add", 1, "t");
        Check("the overlay is told about a change at once", (await NextData()).Contains("\"value\":1"));

        async Task<HttpStatusCode> Hook(string body, string? key, HttpMethod? method = null, string? url = null)
        {
            using var request = new HttpRequestMessage(method ?? HttpMethod.Post, url ?? server.WebhookUrl) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
            if (key != null) request.Headers.Add("X-Key", key);
            using var response = await http.SendAsync(request);
            return response.StatusCode;
        }
        engine.Apply(psychos.Id, "set", 9, "t");
        Check("webhook command can only subtract", await Hook("""{"counter":"Psychos","action":"add","amount":4}""", "s3cret") == HttpStatusCode.BadRequest
            && await Hook("""{"counter":"Psychos","action":"subtract","amount":4}""", "s3cret") == HttpStatusCode.OK && Value(psychos) == 5);
        engine.Edit(_ => { engine.Profile.Rules.Clear(); engine.Profile.Rules.Add(new Rule { Gift = "Rose", Action = "subtract", Amount = 1, CounterId = psychos.Id }); });
        Check("webhook gift runs the rules", await Hook("""{"event":"gift","gift":"Rose","user":"d","count":2,"id":"w1"}""", "s3cret") == HttpStatusCode.OK && Value(psychos) == 3);
        Check("webhook rejects a wrong header, secret, method and junk",
            await Hook("{}", "wrong") == HttpStatusCode.Unauthorized && await Hook("{}", "s3cret", url: "http://localhost:8931/hook/guess") == HttpStatusCode.NotFound
            && await Hook("{}", "s3cret", HttpMethod.Put) == HttpStatusCode.MethodNotAllowed && await Hook("not json", "s3cret") == HttpStatusCode.BadRequest
            && await Hook(new string('x', 70000), "s3cret") == HttpStatusCode.RequestEntityTooLarge && Value(psychos) == 3);
        var move = """{"ID":{"x":100,"y":200,"scale":2}}""".Replace("ID", psychos.Id);
        async Task<HttpStatusCode> Save(string token)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "http://localhost:8931/layout") { Content = new StringContent(move) };
            request.Headers.Add("X-Edit", token);
            using var response = await http.SendAsync(request);
            return response.StatusCode;
        }
        Check("only the editor can move counters", await Save("x") == HttpStatusCode.Forbidden && await Save(server.EditToken) == HttpStatusCode.OK
            && engine.Layout.Positions[psychos.Id] is { X: 100, Y: 200, Scale: 2 } && engine.Layout.Direction == "free");

        // a pretend TikFinity feed, to prove the connection and reconnect
        var feed = new HttpListener();
        feed.Prefixes.Add("http://localhost:8932/");
        feed.Start();
        var serving = Task.Run(async () =>
        {
            var context = await feed.GetContextAsync();
            var socket = (await context.AcceptWebSocketAsync(null)).WebSocket;
            var message = Encoding.UTF8.GetBytes("""{"event":"gift","data":{"giftName":"Rose","uniqueId":"e","repeatCount":1,"msgId":"f1"}}""");
            await socket.SendAsync(message, WebSocketMessageType.Text, true, default);
            await Task.Delay(1500);
            socket.Abort();
        });
        using var connector = new SocketConnector();
        connector.Start("ws://localhost:8932/", json => { if (StreamEngine.FromTikFinity(json) is { } gift) engine.Receive(gift); });
        for (var i = 0; i < 50 && Value(psychos) != 2; i++) await Task.Delay(100);
        Check("a WebSocket feed's gift reaches the counter", Value(psychos) == 2);
        await serving;
        feed.Close();
        for (var i = 0; i < 50 && connector.Status == "Connected"; i++) await Task.Delay(100);
        Check("a dropped feed is reported and retried", connector.Status is "Not reachable, trying again" or "Connecting…");
        connector.Start("http://nope", _ => { });
        Check("a wrong address is explained", connector.Status.StartsWith("The address must start"));
        return failed;
    }
}
