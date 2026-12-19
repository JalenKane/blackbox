using System.Speech.Recognition;

namespace Blackbox.Core;

/// <summary>
/// Listens for one spoken phrase with Windows' own offline recognizer. A single-phrase grammar costs very
/// little, nothing is recorded or sent anywhere, and the microphone is only open while this is running.
/// </summary>
public sealed class VoiceClip : IDisposable
{
    public static readonly string[] Phrases = ["core clip that", "core clip it"];
    private const float Confidence = 0.72f;
    private SpeechRecognitionEngine? _engine;
    private DateTime _last;

    public event Action? Heard;
    public bool Listening => _engine != null;
    public string Problem { get; private set; } = "";

    public static SpeechRecognitionEngine CreateEngine()
    {
        var recognizer = SpeechRecognitionEngine.InstalledRecognizers().FirstOrDefault(r => r.Culture.TwoLetterISOLanguageName == "en")
                         ?? throw new InvalidOperationException("Windows has no English speech recognizer installed.");
        var engine = new SpeechRecognitionEngine(recognizer);
        engine.LoadGrammar(new Grammar(new GrammarBuilder(new Choices(Phrases)) { Culture = recognizer.Culture }));
        return engine;
    }

    public static bool Accepts(string text, float confidence) => confidence >= Confidence && Phrases.Contains(text.ToLowerInvariant());

    public bool Start()
    {
        if (_engine != null) return true;
        SpeechRecognitionEngine? engine = null;
        try
        {
            engine = CreateEngine();
            engine.SetInputToDefaultAudioDevice();
            engine.SpeechRecognized += (_, e) =>
            {
                if (!Accepts(e.Result.Text, e.Result.Confidence) || DateTime.UtcNow - _last < TimeSpan.FromSeconds(3)) return;
                _last = DateTime.UtcNow;
                Heard?.Invoke();
            };
            engine.RecognizeAsync(RecognizeMode.Multiple);
            _engine = engine;
            Problem = "";
            return true;
        }
        catch (Exception e)
        {
            engine?.Dispose();
            Problem = "Voice command unavailable: " + e.Message;
            Log.Warn(Problem);
            return false;
        }
    }

    public void Stop()
    {
        if (_engine == null) return;
        try { _engine.RecognizeAsyncCancel(); _engine.Dispose(); }
        catch (Exception e) { Log.Warn("Voice stop: " + e.Message); }
        _engine = null;
    }

    public void Dispose() => Stop();
}
