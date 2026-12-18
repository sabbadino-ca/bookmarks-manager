using System.Globalization;
using Anthropic;
using Anthropic.Models.Beta.Sessions;
using Anthropic.Models.Beta.Sessions.Events;
using Microsoft.Extensions.Options;

namespace BookmarksManager.Api.Search;

public interface ISearchAgentClient
{
    bool IsConfigured { get; }

    /// <summary>
    /// Runs one search session: the user's memory store is mounted read-only, the message is sent,
    /// and the final text message of the agent is returned.
    /// </summary>
    /// <param name="onSessionCreated">Called with the session id as soon as the session exists (used for Cancel).</param>
    Task<string> RunAsync(string memoryStoreId, string title, string message, Action<string> onSessionCreated, CancellationToken ct);

    Task InterruptAsync(string sessionId, CancellationToken ct = default);
}

/// <summary>Search agent on Claude Managed Agents (beta). The SDK sets the beta header.</summary>
public sealed class ClaudeSearchAgentClient(AnthropicClient client, IOptions<ClaudeOptions> options, ILogger<ClaudeSearchAgentClient> logger)
    : ISearchAgentClient
{
    private const string MountInstructions =
        "The bookmark collection of the person who asks. Read README.md first. Read-only.";

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(options.Value.SearchAgentId) && !string.IsNullOrWhiteSpace(options.Value.SearchEnvironmentId);

    public async Task<string> RunAsync(string memoryStoreId, string title, string message, Action<string> onSessionCreated, CancellationToken ct)
    {
        var o = options.Value;
        var cents = ((long)Math.Ceiling(o.SearchBudgetUsd * 100)).ToString(CultureInfo.InvariantCulture);

        var session = await client.Beta.Sessions.Create(new SessionCreateParams
        {
            Agent = o.SearchAgentId!,
            EnvironmentID = o.SearchEnvironmentId!,
            Title = title,
            Resources =
            [
                new BetaManagedAgentsMemoryStoreResourceParam
                {
                    MemoryStoreID = memoryStoreId,
                    Access = Access.ReadOnly,
                    Instructions = MountInstructions,
                },
            ],
            Budget = new BetaManagedAgentsBudgetLimit { MaxListCost = new() { Amount = cents, Currency = "USD" } },
            AsyncTools = new BetaManagedAgentsSessionAsyncToolsEnabledParams(),
        }, ct);
        onSessionCreated(session.ID);
        logger.LogInformation("Search session {Session} created.", session.ID);

        // Open the stream first, then send the message, so no event is lost.
        var stream = client.Beta.Sessions.Events.StreamStreaming(session.ID, new EventStreamParams(), ct);
        await using var enumerator = stream.GetAsyncEnumerator(ct);

        await client.Beta.Sessions.Events.Send(session.ID, new EventSendParams
        {
            Events =
            [
                new BetaManagedAgentsUserMessageEventParams
                {
                    Content = [new BetaManagedAgentsTextBlock { Text = message }],
                },
            ],
        }, ct);

        string? lastText = null;
        while (await enumerator.MoveNextAsync())
        {
            var evt = enumerator.Current;
            if (evt.TryPickAgentMessageEvent(out var agentMessage))
            {
                var text = string.Concat(agentMessage.Content
                    .Select(c => c.TryPickBetaManagedAgentsTextBlock(out var t) ? t.Text : ""));
                if (!string.IsNullOrWhiteSpace(text)) lastText = text;
            }
            else if (evt.TryPickSessionStatusIdleEvent(out var idle))
            {
                if (idle.StopReason.TryPickBetaManagedAgentsSessionEndTurn(out _))
                    return lastText ?? throw new SearchFailedException("The search agent stopped without an answer.");
                if (idle.StopReason.TryPickBetaManagedAgentsSessionBudgetReached(out _))
                {
                    await InterruptAsync(session.ID, CancellationToken.None);
                    throw new SearchFailedException("The search reached its cost limit. Try a smaller folder or a more precise text.");
                }
                if (idle.StopReason.TryPickBetaManagedAgentsSessionRequiresAction(out _))
                {
                    await InterruptAsync(session.ID, CancellationToken.None);
                    throw new SearchFailedException("The search agent asked for an approval. Check the agent configuration (bash must be always_allow).");
                }
                if (idle.StopReason.TryPickBetaManagedAgentsSessionRetriesExhausted(out _))
                    throw new SearchFailedException("The search agent failed after retries.");
            }
            else if (evt.TryPickSessionErrorEvent(out var error))
            {
                logger.LogWarning("Search session {Session} error event: {Error}", session.ID, error);
            }
            else if (evt.TryPickSessionStatusTerminatedEvent(out _))
            {
                return lastText ?? throw new SearchFailedException("The search session ended without an answer.");
            }
        }
        throw new SearchFailedException("The connection to the search session closed before the answer.");
    }

    public async Task InterruptAsync(string sessionId, CancellationToken ct = default)
    {
        try
        {
            await client.Beta.Sessions.Events.Send(sessionId, new EventSendParams
            {
                Events = [new BetaManagedAgentsUserInterruptEventParams()],
            }, ct);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Cannot interrupt search session {Session}.", sessionId);
        }
    }
}

public sealed class SearchFailedException(string message) : Exception(message);
