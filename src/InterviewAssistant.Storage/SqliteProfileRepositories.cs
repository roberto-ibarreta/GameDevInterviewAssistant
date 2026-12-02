using System.Text.Json;
using InterviewAssistant.Core.Mock;
using InterviewAssistant.Core.Profiles;
using Microsoft.Data.Sqlite;

namespace InterviewAssistant.Storage;

/// <summary>Candidate profiles, facts and projects. Deleting a profile cascades to everything it owns.</summary>
public sealed class SqliteCandidateProfileRepository(string databasePath, TimeProvider? time = null) : SqliteStore(databasePath), ICandidateProfileRepository
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    private static CandidateProfileRecord ReadProfile(SqliteDataReader r) => new()
    {
        Id = r.GetString(0), Name = r.GetString(1), ProfessionalTitle = r.GetString(2), Summary = r.GetString(3),
        YearsOfExperience = r.IsDBNull(4) ? null : r.GetInt32(4), PreferredInterviewLanguage = r.GetString(5),
        CreatedUtc = FromDb(r.GetString(6)), UpdatedUtc = FromDb(r.GetString(7)),
    };

    private const string ProfileColumns = "id, name, title, summary, years, preferred_language, created_utc, updated_utc";

    public async Task<IReadOnlyList<CandidateProfileRecord>> ListAsync(CancellationToken ct = default) =>
        await QueryAsync($"SELECT {ProfileColumns} FROM candidate_profiles ORDER BY name COLLATE NOCASE;", ReadProfile, ct).ConfigureAwait(false);

    public async Task<CandidateProfileRecord?> GetAsync(string id, CancellationToken ct = default) =>
        (await QueryAsync($"SELECT {ProfileColumns} FROM candidate_profiles WHERE id = $id;", ReadProfile, ct, ("$id", id)).ConfigureAwait(false)).FirstOrDefault();

    public async Task UpsertAsync(CandidateProfileRecord p, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(p.Name)) throw new ArgumentException("Profile name cannot be empty.");
        var now = _time.GetUtcNow();
        await ExecAsync("""
            INSERT INTO candidate_profiles(id, name, title, summary, years, preferred_language, created_utc, updated_utc)
            VALUES ($id, $name, $title, $summary, $years, $lang, $created, $updated)
            ON CONFLICT(id) DO UPDATE SET name = $name, title = $title, summary = $summary, years = $years, preferred_language = $lang, updated_utc = $updated;
            """, ct, ("$id", p.Id), ("$name", p.Name.Trim()), ("$title", p.ProfessionalTitle), ("$summary", p.Summary), ("$years", Db(p.YearsOfExperience)),
            ("$lang", p.PreferredInterviewLanguage), ("$created", ToDb(p.CreatedUtc == default ? now : p.CreatedUtc)), ("$updated", ToDb(now))).ConfigureAwait(false);
    }

    public Task DeleteAsync(string id, CancellationToken ct = default) => ExecAsync("DELETE FROM candidate_profiles WHERE id = $id;", ct, ("$id", id));

    public async Task<CandidateProfileRecord> DuplicateAsync(string id, string newName, CancellationToken ct = default)
    {
        var source = await GetAsync(id, ct).ConfigureAwait(false) ?? throw new InvalidOperationException("Profile not found.");
        var now = _time.GetUtcNow();
        var copy = source with { Id = Guid.NewGuid().ToString("N"), Name = newName, CreatedUtc = now, UpdatedUtc = now };
        await UpsertAsync(copy, ct).ConfigureAwait(false);
        var facts = await GetFactsAsync(id, ct).ConfigureAwait(false);
        await UpsertFactsAsync(facts.Select(f => f with { Id = Guid.NewGuid().ToString("N"), ProfileId = copy.Id }).ToList(), ct).ConfigureAwait(false);
        foreach (var project in await GetProjectsAsync(id, ct).ConfigureAwait(false))
            await UpsertProjectAsync(project with { Id = Guid.NewGuid().ToString("N"), ProfileId = copy.Id }, ct).ConfigureAwait(false);
        return copy;
    }

    private static CandidateFact ReadFact(SqliteDataReader r) => new()
    {
        Id = r.GetString(0), ProfileId = r.GetString(1), Category = (FactCategory)r.GetInt32(2), Value = r.GetString(3), Details = r.GetString(4),
        Source = r.GetString(5), SourceExcerpt = r.GetString(6), Status = (VerificationStatus)r.GetInt32(7), Correction = Str(r, 8), UpdatedUtc = FromDb(r.GetString(9)),
    };

    public async Task<IReadOnlyList<CandidateFact>> GetFactsAsync(string profileId, CancellationToken ct = default) =>
        await QueryAsync("SELECT id, profile_id, category, value, details, source, source_excerpt, status, correction, updated_utc FROM candidate_facts WHERE profile_id = $p ORDER BY category, rowid;",
            ReadFact, ct, ("$p", profileId)).ConfigureAwait(false);

    public Task UpsertFactAsync(CandidateFact fact, CancellationToken ct = default) => UpsertFactsAsync([fact], ct);

    public async Task UpsertFactsAsync(IReadOnlyList<CandidateFact> facts, CancellationToken ct = default)
    {
        if (facts.Count == 0) return;
        await using var c = await OpenAsync(ct).ConfigureAwait(false);
        await using var tx = (SqliteTransaction)await c.BeginTransactionAsync(ct).ConfigureAwait(false);
        var now = ToDb(_time.GetUtcNow());
        foreach (var f in facts)
            await ExecAsync(c, """
                INSERT INTO candidate_facts(id, profile_id, category, value, details, source, source_excerpt, status, correction, updated_utc)
                VALUES ($id, $p, $cat, $v, $d, $s, $x, $st, $corr, $u)
                ON CONFLICT(id) DO UPDATE SET category = $cat, value = $v, details = $d, source = $s, source_excerpt = $x, status = $st, correction = $corr, updated_utc = $u;
                """, ct, tx, ("$id", f.Id), ("$p", f.ProfileId), ("$cat", (int)f.Category), ("$v", f.Value), ("$d", f.Details), ("$s", f.Source),
                ("$x", f.SourceExcerpt), ("$st", (int)f.Status), ("$corr", f.Correction), ("$u", now)).ConfigureAwait(false);
        await tx.CommitAsync(ct).ConfigureAwait(false);
    }

    public Task DeleteFactAsync(string factId, CancellationToken ct = default) => ExecAsync("DELETE FROM candidate_facts WHERE id = $id;", ct, ("$id", factId));

    public async Task<IReadOnlyList<ProjectRecord>> GetProjectsAsync(string profileId, CancellationToken ct = default) =>
        await QueryAsync("SELECT data FROM project_records WHERE profile_id = $p ORDER BY name COLLATE NOCASE;",
            r => JsonSerializer.Deserialize<ProjectRecord>(r.GetString(0), Json)!, ct, ("$p", profileId)).ConfigureAwait(false);

    public async Task UpsertProjectAsync(ProjectRecord p, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(p.Name)) throw new ArgumentException("Project name cannot be empty.");
        var now = _time.GetUtcNow();
        var stored = p with { UpdatedUtc = now };
        await ExecAsync("""
            INSERT INTO project_records(id, profile_id, name, data, status, updated_utc) VALUES ($id, $p, $name, $data, $st, $u)
            ON CONFLICT(id) DO UPDATE SET name = $name, data = $data, status = $st, updated_utc = $u;
            """, ct, ("$id", p.Id), ("$p", p.ProfileId), ("$name", p.Name.Trim()), ("$data", JsonSerializer.Serialize(stored, Json)), ("$st", (int)p.Status), ("$u", ToDb(now))).ConfigureAwait(false);
    }

    public Task DeleteProjectAsync(string projectId, CancellationToken ct = default) => ExecAsync("DELETE FROM project_records WHERE id = $id;", ct, ("$id", projectId));
}

public sealed class SqliteJobProfileRepository(string databasePath, TimeProvider? time = null) : SqliteStore(databasePath), IJobProfileRepository
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    public async Task<IReadOnlyList<JobProfile>> ListAsync(CancellationToken ct = default) =>
        await QueryAsync("SELECT data FROM job_profiles ORDER BY updated_utc DESC;", r => JsonSerializer.Deserialize<JobProfile>(r.GetString(0), Json)!, ct).ConfigureAwait(false);

    public async Task<JobProfile?> GetAsync(string id, CancellationToken ct = default) =>
        (await QueryAsync("SELECT data FROM job_profiles WHERE id = $id;", r => JsonSerializer.Deserialize<JobProfile>(r.GetString(0), Json)!, ct, ("$id", id)).ConfigureAwait(false)).FirstOrDefault();

    public async Task UpsertAsync(JobProfile job, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(job.PositionTitle)) throw new ArgumentException("Position title cannot be empty.");
        var now = _time.GetUtcNow();
        var stored = job with { CreatedUtc = job.CreatedUtc == default ? now : job.CreatedUtc, UpdatedUtc = now };
        await ExecAsync("""
            INSERT INTO job_profiles(id, company, position, candidate_profile_id, data, created_utc, updated_utc) VALUES ($id, $co, $pos, $cand, $data, $c, $u)
            ON CONFLICT(id) DO UPDATE SET company = $co, position = $pos, candidate_profile_id = $cand, data = $data, updated_utc = $u;
            """, ct, ("$id", job.Id), ("$co", job.CompanyName), ("$pos", job.PositionTitle), ("$cand", job.CandidateProfileId),
            ("$data", JsonSerializer.Serialize(stored, Json)), ("$c", ToDb(stored.CreatedUtc)), ("$u", ToDb(now))).ConfigureAwait(false);
    }

    public Task DeleteAsync(string id, CancellationToken ct = default) => ExecAsync("DELETE FROM job_profiles WHERE id = $id;", ct, ("$id", id));

    public async Task<IReadOnlyList<JobRequirement>> GetRequirementsAsync(string jobId, CancellationToken ct = default) =>
        await QueryAsync("SELECT id, job_id, category, text, status, source FROM job_requirements WHERE job_id = $j ORDER BY sequence, rowid;",
            r => new JobRequirement { Id = r.GetString(0), JobId = r.GetString(1), Category = (RequirementCategory)r.GetInt32(2), Text = r.GetString(3), Status = (VerificationStatus)r.GetInt32(4), Source = r.GetString(5) },
            ct, ("$j", jobId)).ConfigureAwait(false);

    public async Task ReplaceRequirementsAsync(string jobId, IReadOnlyList<JobRequirement> requirements, CancellationToken ct = default)
    {
        await using var c = await OpenAsync(ct).ConfigureAwait(false);
        await using var tx = (SqliteTransaction)await c.BeginTransactionAsync(ct).ConfigureAwait(false);
        await ExecAsync(c, "DELETE FROM job_requirements WHERE job_id = $j;", ct, tx, ("$j", jobId)).ConfigureAwait(false);
        for (var i = 0; i < requirements.Count; i++)
            await InsertRequirement(c, tx, requirements[i] with { JobId = jobId }, i, ct).ConfigureAwait(false);
        await tx.CommitAsync(ct).ConfigureAwait(false);
    }

    public async Task UpsertRequirementAsync(JobRequirement r, CancellationToken ct = default)
    {
        await using var c = await OpenAsync(ct).ConfigureAwait(false);
        await InsertRequirement(c, null, r, null, ct).ConfigureAwait(false);
    }

    private static Task<int> InsertRequirement(SqliteConnection c, SqliteTransaction? tx, JobRequirement r, int? sequence, CancellationToken ct) =>
        ExecAsync(c, """
            INSERT INTO job_requirements(id, job_id, category, text, status, source, sequence) VALUES ($id, $j, $cat, $t, $st, $src, COALESCE($seq, (SELECT COALESCE(MAX(sequence), 0) + 1 FROM job_requirements WHERE job_id = $j)))
            ON CONFLICT(id) DO UPDATE SET category = $cat, text = $t, status = $st, source = $src;
            """, ct, tx, ("$id", r.Id), ("$j", r.JobId), ("$cat", (int)r.Category), ("$t", r.Text), ("$st", (int)r.Status), ("$src", r.Source), ("$seq", sequence));

    /// <summary>Deletes one requirement.</summary>
    public Task DeleteRequirementAsync(string id, CancellationToken ct = default) => ExecAsync("DELETE FROM job_requirements WHERE id = $id;", ct, ("$id", id));
}

public sealed class SqliteMockInterviewRepository(string databasePath) : SqliteStore(databasePath), IMockInterviewRepository
{
    private const string SessionColumns = "id, title, config, started_utc, ended_utc, status, overall_score, provider, model, report";

    private static MockInterviewSession ReadSession(SqliteDataReader r) => new()
    {
        Id = r.GetString(0), Title = r.GetString(1), Config = JsonSerializer.Deserialize<MockInterviewConfig>(r.GetString(2), Json)!,
        StartedUtc = FromDb(r.GetString(3)), EndedUtc = FromDbNullable(r, 4), Status = (MockSessionStatus)r.GetInt32(5),
        OverallScore = r.IsDBNull(6) ? null : r.GetDouble(6), Provider = r.GetString(7), Model = r.GetString(8),
        Report = r.IsDBNull(9) ? null : JsonSerializer.Deserialize<MockInterviewReport>(r.GetString(9), Json),
    };

    public Task CreateSessionAsync(MockInterviewSession s, CancellationToken ct = default) =>
        ExecAsync($"""
            INSERT INTO mock_sessions(id, title, role, config, candidate_profile_id, job_profile_id, started_utc, ended_utc, status, overall_score, provider, model, report)
            VALUES ($id, $title, $role, $config, (SELECT id FROM candidate_profiles WHERE id = $cand), (SELECT id FROM job_profiles WHERE id = $job), $start, $end, $status, $score, $prov, $model, $report);
            """, ct, Params(s));

    public Task UpdateSessionAsync(MockInterviewSession s, CancellationToken ct = default) =>
        ExecAsync("""
            UPDATE mock_sessions SET title = $title, role = $role, config = $config, ended_utc = $end, status = $status, overall_score = $score,
                provider = $prov, model = $model, report = $report WHERE id = $id;
            """, ct, Params(s));

    private static (string, object?)[] Params(MockInterviewSession s) =>
    [
        ("$id", s.Id), ("$title", s.Title), ("$role", s.Config.EffectiveRole), ("$config", JsonSerializer.Serialize(s.Config, Json)),
        ("$cand", s.Config.CandidateProfileId), ("$job", s.Config.JobProfileId), ("$start", ToDb(s.StartedUtc)), ("$end", ToDb(s.EndedUtc)),
        ("$status", (int)s.Status), ("$score", Db(s.OverallScore)), ("$prov", s.Provider), ("$model", s.Model),
        ("$report", s.Report is null ? null : JsonSerializer.Serialize(s.Report, Json)),
    ];

    public async Task<MockInterviewSession?> GetSessionAsync(string id, CancellationToken ct = default) =>
        (await QueryAsync($"SELECT {SessionColumns} FROM mock_sessions WHERE id = $id;", ReadSession, ct, ("$id", id)).ConfigureAwait(false)).FirstOrDefault();

    public async Task<IReadOnlyList<MockInterviewSession>> ListSessionsAsync(MockSessionFilter? f = null, CancellationToken ct = default)
    {
        var where = new List<string>();
        var p = new List<(string, object?)>();
        if (!string.IsNullOrWhiteSpace(f?.Role)) { where.Add("role = $role"); p.Add(("$role", f!.Role)); }
        if (f?.FromUtc is { } from) { where.Add("started_utc >= $from"); p.Add(("$from", ToDb(from))); }
        if (f?.ToUtc is { } to) { where.Add("started_utc <= $to"); p.Add(("$to", ToDb(to))); }
        if (!string.IsNullOrWhiteSpace(f?.CandidateProfileId)) { where.Add("candidate_profile_id = $cand"); p.Add(("$cand", f!.CandidateProfileId)); }
        if (!string.IsNullOrWhiteSpace(f?.JobProfileId)) { where.Add("job_profile_id = $job"); p.Add(("$job", f!.JobProfileId)); }
        if (!string.IsNullOrWhiteSpace(f?.Category)) { where.Add("EXISTS (SELECT 1 FROM mock_turns t WHERE t.session_id = mock_sessions.id AND t.category = $cat)"); p.Add(("$cat", f!.Category)); }
        var sql = $"SELECT {SessionColumns} FROM mock_sessions {(where.Count > 0 ? "WHERE " + string.Join(" AND ", where) : "")} ORDER BY started_utc DESC;";
        return await QueryAsync(sql, ReadSession, ct, [.. p]).ConfigureAwait(false);
    }

    public Task DeleteSessionAsync(string id, CancellationToken ct = default) => ExecAsync("DELETE FROM mock_sessions WHERE id = $id;", ct, ("$id", id));

    public async Task<long> AddTurnAsync(MockTurn t, CancellationToken ct = default)
    {
        await using var c = await OpenAsync(ct).ConfigureAwait(false);
        var rows = await QueryAsync(c, """
            INSERT INTO mock_turns(session_id, sequence, category, question, answer, answer_source, transcript_confidence, assistance, skipped, asked_utc, answered_utc, overall, evaluation)
            VALUES ($s, $seq, $cat, $q, $a, $src, $conf, $assist, $skip, $asked, $answered, $overall, $eval) RETURNING id;
            """, r => r.GetInt64(0), ct, null, TurnParams(t)).ConfigureAwait(false);
        return rows[0];
    }

    public Task UpdateTurnAsync(MockTurn t, CancellationToken ct = default) =>
        ExecAsync("""
            UPDATE mock_turns SET category = $cat, question = $q, answer = $a, answer_source = $src, transcript_confidence = $conf, assistance = $assist,
                skipped = $skip, answered_utc = $answered, overall = $overall, evaluation = $eval WHERE id = $id;
            """, ct, [.. TurnParams(t), ("$id", t.Id)]);

    private static (string, object?)[] TurnParams(MockTurn t) =>
    [
        ("$s", t.SessionId), ("$seq", t.Sequence), ("$cat", t.Question.Category), ("$q", JsonSerializer.Serialize(t.Question, Json)), ("$a", t.Answer),
        ("$src", t.AnswerSource), ("$conf", Db(t.TranscriptConfidence)), ("$assist", string.Join(",", t.AssistanceUsed)), ("$skip", t.Skipped ? 1 : 0),
        ("$asked", ToDb(t.AskedUtc)), ("$answered", ToDb(t.AnsweredUtc)), ("$overall", Db(t.Evaluation?.Overall)),
        ("$eval", t.Evaluation is null ? null : JsonSerializer.Serialize(t.Evaluation, Json)),
    ];

    public async Task<IReadOnlyList<MockTurn>> GetTurnsAsync(string sessionId, CancellationToken ct = default) =>
        await QueryAsync("""
            SELECT id, session_id, sequence, question, answer, answer_source, transcript_confidence, assistance, skipped, asked_utc, answered_utc, evaluation
            FROM mock_turns WHERE session_id = $s ORDER BY sequence, id;
            """, r => new MockTurn
            {
                Id = r.GetInt64(0), SessionId = r.GetString(1), Sequence = r.GetInt32(2), Question = JsonSerializer.Deserialize<MockQuestion>(r.GetString(3), Json)!,
                Answer = r.GetString(4), AnswerSource = r.GetString(5), TranscriptConfidence = r.IsDBNull(6) ? null : r.GetDouble(6),
                AssistanceUsed = r.GetString(7).Split(',', StringSplitOptions.RemoveEmptyEntries).Select(Enum.Parse<AssistanceKind>).ToList(),
                Skipped = r.GetInt64(8) != 0, AskedUtc = FromDb(r.GetString(9)), AnsweredUtc = FromDbNullable(r, 10),
                Evaluation = r.IsDBNull(11) ? null : JsonSerializer.Deserialize<TurnEvaluation>(r.GetString(11), Json),
            }, ct, ("$s", sessionId)).ConfigureAwait(false);
}

public sealed class SqlitePreparationReportRepository(string databasePath, TimeProvider? time = null) : SqliteStore(databasePath), IPreparationReportRepository
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    public async Task<IReadOnlyList<PreparationReport>> ListAsync(CancellationToken ct = default) =>
        await QueryAsync("SELECT data FROM preparation_reports ORDER BY updated_utc DESC;", r => JsonSerializer.Deserialize<PreparationReport>(r.GetString(0), Json)!, ct).ConfigureAwait(false);

    public async Task<PreparationReport?> GetAsync(string id, CancellationToken ct = default) =>
        (await QueryAsync("SELECT data FROM preparation_reports WHERE id = $id;", r => JsonSerializer.Deserialize<PreparationReport>(r.GetString(0), Json)!, ct, ("$id", id)).ConfigureAwait(false)).FirstOrDefault();

    public async Task SaveAsync(PreparationReport report, CancellationToken ct = default)
    {
        var now = _time.GetUtcNow();
        var stored = report with { CreatedUtc = report.CreatedUtc == default ? now : report.CreatedUtc, UpdatedUtc = now };
        await ExecAsync("""
            INSERT INTO preparation_reports(id, title, candidate_profile_id, job_profile_id, data, created_utc, updated_utc)
            VALUES ($id, $t, (SELECT id FROM candidate_profiles WHERE id = $cand), (SELECT id FROM job_profiles WHERE id = $job), $data, $c, $u)
            ON CONFLICT(id) DO UPDATE SET title = $t, data = $data, updated_utc = $u;
            """, ct, ("$id", stored.Id), ("$t", stored.Title), ("$cand", stored.CandidateProfileId), ("$job", stored.JobProfileId),
            ("$data", JsonSerializer.Serialize(stored, Json)), ("$c", ToDb(stored.CreatedUtc)), ("$u", ToDb(now))).ConfigureAwait(false);
    }

    public Task DeleteAsync(string id, CancellationToken ct = default) => ExecAsync("DELETE FROM preparation_reports WHERE id = $id;", ct, ("$id", id));
}
