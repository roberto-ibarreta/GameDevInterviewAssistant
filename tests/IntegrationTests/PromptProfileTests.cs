using InterviewAssistant.App;
using InterviewAssistant.App.Services;
using InterviewAssistant.App.ViewModels;
using InterviewAssistant.Core;
using InterviewAssistant.Core.Abstractions;
using InterviewAssistant.Core.Models;
using InterviewAssistant.Core.Prompting;
using InterviewAssistant.Core.Settings;
using InterviewAssistant.Storage;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace IntegrationTests;

public class PromptProfileRepositoryTests : IAsyncLifetime
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "gdia-pp-" + Guid.NewGuid().ToString("N"));
    private string Db => Path.Combine(_dir, "sessions.db");

    public ValueTask InitializeAsync() { Directory.CreateDirectory(_dir); return ValueTask.CompletedTask; }

    public ValueTask DisposeAsync()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
        return ValueTask.CompletedTask;
    }

    private async Task<SqlitePromptProfileRepository> CreateAsync()
    {
        await new SqliteSessionRepository(Db).InitializeAsync();
        return new SqlitePromptProfileRepository(Db);
    }

    [Fact]
    public async Task Versions_are_append_only_and_restorable()
    {
        var repo = await CreateAsync();
        var p = await repo.CreateAsync("Unity", "v1 text {{latest_question}}", "first");
        Assert.Equal(1, p.CurrentVersion);

        var same = await repo.SaveVersionAsync(p.Id, "v1 text {{latest_question}}", "no change");
        Assert.Equal(1, same.CurrentVersion); // unchanged template creates no version

        var v2 = await repo.SaveVersionAsync(p.Id, "v2 text\r\n{{latest_question}}", "second");
        Assert.Equal(2, v2.CurrentVersion);
        Assert.Equal("v2 text\n{{latest_question}}", v2.Template); // CRLF normalised

        var restored = await repo.RestoreVersionAsync(p.Id, 1);
        Assert.Equal(3, restored.CurrentVersion);
        Assert.Equal("v1 text {{latest_question}}", restored.Template);

        var versions = await repo.GetVersionsAsync(p.Id);
        Assert.Equal([3, 2, 1], versions.Select(v => v.Version));
        Assert.Equal("Restored from v1", versions[0].Note);
    }

    [Fact]
    public async Task Rename_duplicate_delete_and_validation()
    {
        var repo = await CreateAsync();
        var a = await repo.CreateAsync("Godot", "template A", "");
        await repo.RenameAsync(a.Id, "  Godot   senior ");
        Assert.Equal("Godot senior", (await repo.GetAsync(a.Id))!.Name);

        var copy = await repo.DuplicateAsync(a.Id, "Godot senior (copy)");
        Assert.Equal("template A", copy.Template);
        Assert.Equal(2, (await repo.ListAsync()).Count);

        await repo.DeleteAsync(a.Id);
        Assert.Null(await repo.GetAsync(a.Id));
        Assert.Empty(await repo.GetVersionsAsync(a.Id)); // cascade

        await Assert.ThrowsAsync<ArgumentException>(() => repo.CreateAsync("", "t", ""));
        await Assert.ThrowsAsync<ArgumentException>(() => repo.CreateAsync("x", "   ", ""));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => repo.SaveVersionAsync("missing", "t", ""));
    }

    [Fact]
    public async Task Upgrading_a_v1_database_keeps_sessions_and_adds_prompt_tables()
    {
        // Build a schema-v1 database the way Milestone 1/2 did.
        await using (var c = new SqliteConnection($"Data Source={Db}"))
        {
            await c.OpenAsync();
            await using var cmd = c.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE sessions(id TEXT PRIMARY KEY, name TEXT NOT NULL, kind INTEGER NOT NULL, started_utc TEXT NOT NULL, ended_utc TEXT NULL,
                    provider TEXT NOT NULL, model TEXT NOT NULL, language_config TEXT NOT NULL, notes TEXT NOT NULL DEFAULT '');
                CREATE TABLE transcript_segments(id INTEGER PRIMARY KEY AUTOINCREMENT, session_id TEXT NOT NULL REFERENCES sessions(id) ON DELETE CASCADE,
                    channel INTEGER NOT NULL, text TEXT NOT NULL, start_ms INTEGER NOT NULL, end_ms INTEGER NOT NULL, language INTEGER NOT NULL, confidence REAL NULL, utterance_id TEXT NOT NULL);
                CREATE TABLE suggestions(id INTEGER PRIMARY KEY AUTOINCREMENT, session_id TEXT NOT NULL REFERENCES sessions(id) ON DELETE CASCADE,
                    question_id TEXT NOT NULL, question TEXT NOT NULL, category INTEGER NOT NULL, english TEXT NOT NULL, mandarin TEXT NOT NULL, pinyin TEXT NOT NULL,
                    provider TEXT NOT NULL, model TEXT NOT NULL, created_utc TEXT NOT NULL, first_token_ms REAL NULL, first_useful_ms REAL NULL, complete_ms REAL NULL, pinyin_ms REAL NULL);
                INSERT INTO sessions VALUES ('old', 'From M2', 1, '2026-12-01T10:00:00.0000000Z', NULL, 'Mock', 'm', '{}', '');
                PRAGMA user_version = 1;
                """;
            await cmd.ExecuteNonQueryAsync();
        }
        SqliteConnection.ClearAllPools();

        var sessions = new SqliteSessionRepository(Db);
        await sessions.InitializeAsync();
        Assert.Equal("From M2", (await sessions.GetSessionAsync("old"))!.Name);
        var profiles = new SqlitePromptProfileRepository(Db);
        Assert.Empty(await profiles.ListAsync());
        await profiles.CreateAsync("After upgrade", "t", "");
        Assert.Single(await profiles.ListAsync());
    }
}

/// <summary>Prompt Editor workflow through the real view model, DI graph and SQLite.</summary>
public class PromptEditorWorkflowTests : IAsyncLifetime
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "gdia-pe-" + Guid.NewGuid().ToString("N"));

    public ValueTask InitializeAsync() { Directory.CreateDirectory(_dir); return ValueTask.CompletedTask; }

    public ValueTask DisposeAsync()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
        return ValueTask.CompletedTask;
    }

    private sealed class FakeDialogs(string folder) : IDialogService
    {
        public string? NextOpen;
        public bool Confirm(string title, string message) => true;
        public void Info(string title, string message) { }
        public void Error(string title, string message) { }
        public void OpenFolder(string path) { }
        public string? OpenFile(string title, string filter) => NextOpen;
        public string? SaveFile(string title, string filter, string defaultName) => Path.Combine(folder, defaultName);
    }

    [Fact(Timeout = 60000)]
    public async Task Bootstrap_save_activate_export_import_and_test_run()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        App.ConfigureServices(services, new AppPaths(_dir));
        var dialogs = new FakeDialogs(_dir);
        services.AddSingleton<IDialogService>(dialogs);
        var sp = services.BuildServiceProvider();
        await sp.GetRequiredService<ISessionRepository>().InitializeAsync();
        var settings = sp.GetRequiredService<ISettingsService>();
        var vm = sp.GetRequiredService<PromptEditorViewModel>();

        // First visit: the built-in profiles are added and the built-in default becomes active.
        await vm.OnNavigatedToAsync();
        var builtIns = BuiltInPrompts.All.Count;
        Assert.Equal(builtIns, vm.Profiles.Count);
        Assert.Equal(BuiltInPrompts.DefaultId, vm.SelectedProfile!.Id);
        Assert.True(vm.IsActive);
        Assert.True(vm.IsBuiltIn);
        Assert.Equal(vm.SelectedProfile.Id, settings.Current.Prompt.ActiveProfileId);
        Assert.Equal(BuiltInPrompts.All.Select(b => b.Id).Order(), settings.Current.Prompt.SeededBuiltIns.Order());
        Assert.False(vm.HasErrors);

        // Templates with unknown variables cannot be saved.
        vm.Template = "Answer {{latest_qestion}} briefly.";
        Assert.True(vm.HasErrors);
        Assert.Contains(vm.Issues, i => i.Message.Contains("did you mean {{latest_question}}"));
        await vm.SaveVersionCommand.ExecuteAsync(null);
        Assert.Equal(1, vm.SelectedProfile!.CurrentVersion);

        // Edit + save: new version, mirrored into the live template because the profile is active.
        vm.Template = "Answer briefly.\n{{latest_question}}";
        Assert.True(vm.IsDirty);
        await vm.SaveVersionCommand.ExecuteAsync(null);
        Assert.Equal(2, vm.SelectedProfile!.CurrentVersion);
        Assert.Equal("Answer briefly.\n{{latest_question}}", settings.Current.Prompt.UserTemplate);
        Assert.Equal(2, vm.Versions.Count);
        // Version comparison: built-in original vs the edited version.
        vm.DiffLeft = vm.TemplateSources.Single(s => s.Label.StartsWith("Version 1", StringComparison.Ordinal));
        vm.DiffRight = vm.TemplateSources.Single(s => s.Label.StartsWith("Version 2", StringComparison.Ordinal));
        Assert.Contains(vm.DiffLines, l => l.Kind == DiffKind.Added && l.Text == "Answer briefly.");
        Assert.Contains(vm.DiffLines, l => l.Kind == DiffKind.Removed);

        // Export, then import as a new (inactive) profile.
        await vm.ExportCommand.ExecuteAsync(null);
        var exported = Directory.GetFiles(_dir, "*.prompt.json").Single();
        dialogs.NextOpen = exported;
        await vm.ImportCommand.ExecuteAsync(null);
        Assert.Equal(builtIns + 1, vm.Profiles.Count);
        Assert.False(vm.IsActive);
        Assert.Equal("Answer briefly.\n{{latest_question}}", vm.Template);

        // Activating switches the live template; deleting the active profile falls back to the built-in default.
        vm.Template = "Imported and changed.";
        await vm.SaveVersionCommand.ExecuteAsync(null);
        await vm.ActivateCommand.ExecuteAsync(null);
        Assert.Equal("Imported and changed.", settings.Current.Prompt.UserTemplate);
        await vm.DeleteCommand.ExecuteAsync(null);
        Assert.Equal(builtIns, vm.Profiles.Count);
        Assert.Equal(BuiltInPrompts.DefaultId, settings.Current.Prompt.ActiveProfileId);
        Assert.Equal("Answer briefly.\n{{latest_question}}", settings.Current.Prompt.UserTemplate);

        // Restore v1 of the default profile: the built-in text comes back as version 3 (history is append-only).
        vm.SelectedProfile = vm.Profiles.Single(p => p.Id == BuiltInPrompts.DefaultId);
        await vm.OnNavigatedToAsync();
        vm.SelectedVersion = vm.Versions.Single(v => v.Version == 1);
        await vm.RestoreVersionCommand.ExecuteAsync(null);
        Assert.Equal(3, vm.SelectedProfile!.CurrentVersion);
        Assert.Equal(BuiltInPrompts.DefaultTemplate.Replace("\r\n", "\n"), settings.Current.Prompt.UserTemplate);

        // A deleted built-in stays deleted until "Restore built-ins"; other profiles are untouched.
        vm.SelectedProfile = vm.Profiles.Single(p => p.Id == "builtin-custom");
        await vm.OnNavigatedToAsync();
        await vm.DeleteCommand.ExecuteAsync(null);
        await vm.OnNavigatedToAsync();
        Assert.DoesNotContain(vm.Profiles, p => p.Id == "builtin-custom");
        await vm.RestoreBuiltInsCommand.ExecuteAsync(null);
        Assert.Contains(vm.Profiles, p => p.Id == "builtin-custom");
        Assert.Equal(3, vm.Profiles.Single(p => p.Id == BuiltInPrompts.DefaultId).CurrentVersion);

        // Playground run against the (default) mock provider streams a parsed bilingual answer.
        vm.SelectedProfile = vm.Profiles.Single(p => p.Id == BuiltInPrompts.DefaultId);
        await vm.OnNavigatedToAsync();
        vm.PreviousConversation = "Interviewer: Let's talk about netcode.\nCandidate: Sure, I've used Mirror on a prototype.";
        vm.PreviewCommand.Execute(null);
        Assert.Contains("I've used Mirror on a prototype", vm.PreviewText);
        await vm.RunTestCommand.ExecuteAsync(null);
        Assert.NotNull(vm.TestAnswer);
        Assert.True(vm.TestAnswer!.IsMock);
        Assert.NotEmpty(vm.TestAnswer.Sentences);
        Assert.Contains(vm.TestAnswer.Sentences, s => s.PinyinText.Length > 0);
        // A / B comparison runs both prompts.
        vm.CompareWithB = vm.TemplateSources.Single(s => s.Label == "Application default");
        await vm.RunCompareCommand.ExecuteAsync(null);
        Assert.NotNull(vm.TestAnswer);
        Assert.NotNull(vm.TestAnswerB);
        Assert.StartsWith("B · Application default", vm.TestAnswerB!.Variant);
        await sp.DisposeAsync();
    }
}
