using System.Text;
using InterviewAssistant.Core.Display;
using InterviewAssistant.Core.Models;
using InterviewAssistant.Core.Security;
using InterviewAssistant.Core.Settings;
using InterviewAssistant.Storage;
using InterviewAssistant.Windows;

namespace UnitTests;

public sealed class TempDir : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "gdia-tests-" + Guid.NewGuid().ToString("N"));
    public TempDir() => Directory.CreateDirectory(Path);
    public void Dispose()
    {
        try { Directory.Delete(Path, true); } catch (IOException) { }
    }
}

public class SettingsServiceTests
{
    [Fact]
    public async Task Defaults_match_product_requirements()
    {
        using var dir = new TempDir();
        var s = new JsonSettingsService(System.IO.Path.Combine(dir.Path, "settings.json")).Current;
        Assert.Equal(AnswerLanguageMode.Both, s.Language.AnswerLanguage);
        Assert.Equal(BilingualOrder.MandarinFirst, s.Language.DisplayOrder);
        Assert.Equal(PinyinFormat.ToneMarks, s.Language.PinyinFormat);
        Assert.Equal(ResponseStyle.NaturalSpoken, s.Language.ResponseStyle);
        Assert.Equal(TranscriptionLanguageMode.AutoEnglishMandarin, s.Language.TranscriptionLanguage);
        Assert.True(s.Language.ShowPinyin);
        Assert.False(s.Privacy.LogSensitiveContent);
        Assert.False(s.Privacy.RetainRawAudio);
        await Task.CompletedTask;
    }

    [Fact]
    public async Task Update_persists_round_trips_and_raises_changed()
    {
        using var dir = new TempDir();
        var path = System.IO.Path.Combine(dir.Path, "settings.json");
        var svc = new JsonSettingsService(path);
        SettingsChangedEventArgs? args = null;
        svc.Changed += (_, e) => args = e;

        await svc.UpdateAsync(s => s with { Language = s.Language with { AnswerLanguage = AnswerLanguageMode.MandarinOnly, PinyinFormat = PinyinFormat.ToneNumbers } });

        Assert.NotNull(args);
        Assert.Equal(AnswerLanguageMode.Both, args!.Previous.Language.AnswerLanguage);
        Assert.Equal(AnswerLanguageMode.MandarinOnly, args.Current.Language.AnswerLanguage);
        var reloaded = new JsonSettingsService(path).Current;
        Assert.Equal(AnswerLanguageMode.MandarinOnly, reloaded.Language.AnswerLanguage);
        Assert.Equal(PinyinFormat.ToneNumbers, reloaded.Language.PinyinFormat);
        Assert.Contains("\"MandarinOnly\"", await File.ReadAllTextAsync(path)); // enums stored as names
    }

    [Fact]
    public async Task Invalid_values_are_clamped()
    {
        using var dir = new TempDir();
        var svc = new JsonSettingsService(System.IO.Path.Combine(dir.Path, "settings.json"));
        var s = await svc.UpdateAsync(s => s with
        {
            Language = s.Language with { EnglishFontSize = 500, PinyinFontSize = double.NaN, PinyinColor = "red" },
            Overlay = s.Overlay with { Opacity = 0 },
            Providers = [],
        });
        Assert.Equal(LanguageSettings.MaxFont, s.Language.EnglishFontSize);
        Assert.Equal(13, s.Language.PinyinFontSize);
        Assert.Equal("#FF7FB2FF", s.Language.PinyinColor);
        Assert.Equal(0.2, s.Overlay.Opacity);
        Assert.Single(s.Providers); // mock restored
        Assert.Equal(ProviderProfile.MockProfileId, s.ActiveProviderId);
    }

    [Fact]
    public void Corrupt_file_is_backed_up_and_defaults_used()
    {
        using var dir = new TempDir();
        var path = System.IO.Path.Combine(dir.Path, "settings.json");
        File.WriteAllText(path, "{ not json");
        var s = new JsonSettingsService(path).Current;
        Assert.Equal(AnswerLanguageMode.Both, s.Language.AnswerLanguage);
        Assert.Single(Directory.GetFiles(dir.Path, "settings.json.corrupt-*"));
    }

    [Fact]
    public async Task Settings_file_never_contains_api_key_fields()
    {
        using var dir = new TempDir();
        var path = System.IO.Path.Combine(dir.Path, "settings.json");
        var svc = new JsonSettingsService(path);
        await svc.UpdateAsync(s => s with { Providers = [.. s.Providers, new ProviderProfile { Name = "OpenAI", Kind = LlmProviderKind.OpenAI, Endpoint = "https://api.openai.com/v1" }] });
        var json = await File.ReadAllTextAsync(path);
        Assert.DoesNotContain("\"ApiKey\":", json, StringComparison.OrdinalIgnoreCase); // no key-valued property
        Assert.DoesNotContain("sk-", json);
        Assert.DoesNotContain("ActiveProvider\"", json); // computed property not serialized
    }
}

public class DpapiSecretStoreTests
{
    [Fact]
    public async Task Round_trips_and_does_not_store_plaintext()
    {
        using var dir = new TempDir();
        var store = new DpapiSecretStore(dir.Path);
        const string secret = "sk-test-1234567890-SECRET";
        await store.SetAsync("provider.x.apikey", secret);

        Assert.True(await store.ExistsAsync("provider.x.apikey"));
        Assert.Equal(secret, await store.GetAsync("provider.x.apikey"));
        foreach (var f in Directory.GetFiles(dir.Path))
        {
            var bytes = await File.ReadAllBytesAsync(f);
            Assert.DoesNotContain("SECRET", Encoding.UTF8.GetString(bytes));
            Assert.DoesNotContain("provider.x", System.IO.Path.GetFileName(f));
        }

        await store.DeleteAsync("provider.x.apikey");
        Assert.Null(await store.GetAsync("provider.x.apikey"));
    }

    [Fact]
    public async Task Tampered_file_reads_as_absent()
    {
        using var dir = new TempDir();
        var store = new DpapiSecretStore(dir.Path);
        await store.SetAsync("k", "v");
        var file = Directory.GetFiles(dir.Path).Single();
        await File.WriteAllBytesAsync(file, [1, 2, 3, 4]);
        Assert.Null(await store.GetAsync("k"));
    }
}

public class EndpointValidatorTests
{
    [Theory]
    [InlineData("https://api.anthropic.com", true)]
    [InlineData("https://api.openai.com/v1", true)]
    [InlineData("http://localhost:11434", true)]
    [InlineData("http://127.0.0.1:8080/v1", true)]
    [InlineData("http://[::1]:11434", true)]
    [InlineData("http://example.com/v1", false)]
    [InlineData("ftp://example.com", false)]
    [InlineData("https://user:pass@example.com", false)]
    [InlineData("https://example.com/v1?api_key=abc", false)]
    [InlineData("not a url", false)]
    [InlineData("", false)]
    public void Validates_provider_endpoints(string url, bool valid)
    {
        Assert.Equal(valid, EndpointValidator.Validate(url).IsValid);
    }
}

public class ScreenGeometryTests
{
    private static readonly PixelRect Primary = new(0, 0, 1920, 1040);
    private static readonly PixelRect Secondary = new(1920, -200, 2560, 1400);

    [Fact]
    public void Visible_window_is_unchanged()
    {
        var w = new PixelRect(100, 100, 500, 600);
        Assert.Equal(w, ScreenGeometry.EnsureVisible(w, [Primary, Secondary]));
    }

    [Fact]
    public void Window_spanning_two_monitors_is_allowed()
    {
        var w = new PixelRect(1700, 100, 500, 600);
        Assert.Equal(w, ScreenGeometry.EnsureVisible(w, [Primary, Secondary]));
    }

    [Fact]
    public void Window_on_unplugged_monitor_moves_to_nearest()
    {
        var w = new PixelRect(5000, 300, 500, 600); // monitor at x=4480+ was removed
        var fixedRect = ScreenGeometry.EnsureVisible(w, [Primary, Secondary]);
        Assert.Equal(Secondary.Right - 500, fixedRect.Left);
        Assert.Equal(300, fixedRect.Top);
    }

    [Fact]
    public void Window_with_title_strip_offscreen_is_pulled_down()
    {
        var w = new PixelRect(100, -500, 500, 600);
        var fixedRect = ScreenGeometry.EnsureVisible(w, [Primary]);
        Assert.Equal(0, fixedRect.Top);
    }

    [Fact]
    public void Oversized_window_is_shrunk_to_work_area()
    {
        var w = new PixelRect(-3000, 0, 5000, 3000);
        var fixedRect = ScreenGeometry.EnsureVisible(w, [Primary]);
        Assert.Equal(Primary, fixedRect);
    }
}

public class HotkeyGestureTests
{
    [Theory]
    [InlineData("Ctrl+Alt+O", HotkeyModifiers.Control | HotkeyModifiers.Alt, (uint)'O')]
    [InlineData("ctrl + shift + f9", HotkeyModifiers.Control | HotkeyModifiers.Shift, 0x78u)]
    [InlineData("Win+Alt+1", HotkeyModifiers.Win | HotkeyModifiers.Alt, (uint)'1')]
    public void Parses_valid_gestures(string text, HotkeyModifiers mods, uint vk)
    {
        Assert.True(HotkeyGesture.TryParse(text, out var g));
        Assert.Equal(mods, g.Modifiers);
        Assert.Equal(vk, g.VirtualKey);
    }

    [Theory]
    [InlineData("O")]
    [InlineData("Ctrl+Ctrl+O")]
    [InlineData("Ctrl+Hyper+O")]
    [InlineData("Ctrl+F30")]
    [InlineData("")]
    public void Rejects_invalid_gestures(string text)
    {
        Assert.False(HotkeyGesture.TryParse(text, out _));
    }
}
