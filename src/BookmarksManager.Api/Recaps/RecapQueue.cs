using System.Threading.Channels;

namespace BookmarksManager.Api.Recaps;

public sealed record RecapJob(UserEntry User, string BookmarkId);

/// <summary>Jobs for the background recap worker.</summary>
public sealed class RecapQueue
{
    private readonly Channel<RecapJob> _channel = Channel.CreateUnbounded<RecapJob>(new UnboundedChannelOptions { SingleReader = false });

    public void Enqueue(RecapJob job) => _channel.Writer.TryWrite(job);

    public ChannelReader<RecapJob> Reader => _channel.Reader;
}
