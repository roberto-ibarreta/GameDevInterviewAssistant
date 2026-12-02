using System.Diagnostics;
using InterviewAssistant.Core.Abstractions;
using InterviewAssistant.Core.Models;
using InterviewAssistant.Core.Settings;

namespace InterviewAssistant.Transcription.OpenAi;

/// <summary>
/// Verifies credentials and session configuration: connects, sends <c>session.update</c> and waits
/// for <c>session.updated</c> (accepted) or <c>error</c> (rejected). Sends no audio.
/// </summary>
public sealed class OpenAiConnectionTester(IRealtimeConnector connector)
{
    public async Task<ProviderHealth> TestAsync(TranscriptionSettings settings, string? apiKey, TranscriptionLanguageMode language, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(apiKey)) return new ProviderHealth(false, "No API key stored.", null);
        if (!Uri.TryCreate(settings.OpenAiEndpoint, UriKind.Absolute, out var endpoint) || endpoint.Scheme is not ("wss" or "ws"))
            return new ProviderHealth(false, "Endpoint must be a wss:// URL.", null);

        var sw = Stopwatch.StartNew();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        IRealtimeConnection? connection = null;
        try
        {
            connection = await connector.ConnectAsync(endpoint, apiKey, timeout.Token).ConfigureAwait(false);
            await connection.SendAsync(OpenAiRealtimeProtocol.SessionUpdate(settings, language, settings.VocabularyHints), timeout.Token).ConfigureAwait(false);
            while (true)
            {
                var message = await connection.ReceiveAsync(timeout.Token).ConfigureAwait(false);
                if (message is null) return new ProviderHealth(false, "Server closed the connection.", sw.Elapsed);
                var e = OpenAiRealtimeProtocol.Parse(message);
                if (e?.Type == "session.updated")
                    return new ProviderHealth(true, $"Connected; session accepted for {settings.OpenAiModel}.", sw.Elapsed);
                if (e?.Type == "error")
                    return new ProviderHealth(false, $"Rejected: {e.ErrorMessage ?? e.ErrorCode ?? e.ErrorType}", sw.Elapsed);
            }
        }
        catch (RealtimeConnectException ex)
        {
            return new ProviderHealth(false, ex.IsAuthFailure ? "API key rejected (HTTP 401/403)." : OpenAiRealtimeTranscriptionProvider.Sanitize(ex.Message, apiKey), sw.Elapsed);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new ProviderHealth(false, "Timed out waiting for the server.", sw.Elapsed);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new ProviderHealth(false, OpenAiRealtimeTranscriptionProvider.Sanitize(ex.Message, apiKey), sw.Elapsed);
        }
        finally
        {
            if (connection is not null)
            {
                using var close = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await connection.CloseAsync(close.Token).ConfigureAwait(false);
                await connection.DisposeAsync().ConfigureAwait(false);
            }
        }
    }
}
