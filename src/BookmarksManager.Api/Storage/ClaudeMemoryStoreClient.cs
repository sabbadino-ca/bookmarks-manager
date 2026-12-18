using Anthropic;
using Anthropic.Exceptions;
using Anthropic.Models.Beta.MemoryStores;
using Anthropic.Models.Beta.MemoryStores.Memories;

namespace BookmarksManager.Api.Storage;

/// <summary>Memory stores of Claude Managed Agents (beta). The SDK sets the beta header.</summary>
public sealed class ClaudeMemoryStoreClient(AnthropicClient client) : IMemoryStoreClient
{
    public async Task<string> CreateStoreAsync(string name, string description, CancellationToken ct = default)
    {
        var store = await client.Beta.MemoryStores.Create(
            new MemoryStoreCreateParams { Name = name, Description = description }, ct);
        return store.ID;
    }

    public async Task<IReadOnlyList<StoredFile>> ListAllAsync(string storeId, CancellationToken ct = default)
    {
        var result = new List<StoredFile>();
        var page = await client.Beta.MemoryStores.Memories.List(
            storeId,
            new MemoryListParams { PathPrefix = "/", View = BetaManagedAgentsMemoryView.Full, Limit = 100 },
            ct);
        while (true)
        {
            foreach (var item in page.Items)
            {
                if (item.TryPickBetaManagedAgentsMemory(out var memory))
                    result.Add(ToFile(memory));
            }
            if (!page.HasNext()) break;
            page = await page.Next(ct);
        }
        return result;
    }

    public async Task<StoredFile> GetAsync(string storeId, string memoryId, CancellationToken ct = default)
    {
        var memory = await client.Beta.MemoryStores.Memories.Retrieve(
            memoryId,
            new MemoryRetrieveParams { MemoryStoreID = storeId, View = BetaManagedAgentsMemoryView.Full },
            ct);
        return ToFile(memory);
    }

    public async Task<StoredFile> CreateAsync(string storeId, string path, string content, CancellationToken ct = default)
    {
        var memory = await client.Beta.MemoryStores.Memories.Create(
            storeId,
            new MemoryCreateParams { Path = path, Content = content, View = BetaManagedAgentsMemoryView.Full },
            ct);
        return ToFile(memory, content);
    }

    public async Task<StoredFile> UpdateAsync(string storeId, string memoryId, string content, string? expectedSha256, CancellationToken ct = default)
    {
        var parameters = new MemoryUpdateParams
        {
            MemoryStoreID = storeId,
            Content = content,
            View = BetaManagedAgentsMemoryView.Full,
        };
        if (expectedSha256 is not null)
            parameters = parameters with { Precondition = new BetaManagedAgentsPrecondition { ContentSha256 = expectedSha256 } };
        try
        {
            var memory = await client.Beta.MemoryStores.Memories.Update(memoryId, parameters, ct);
            return ToFile(memory, content);
        }
        catch (AnthropicConflictException)
        {
            throw new PreconditionFailedException(memoryId);
        }
    }

    public async Task DeleteAsync(string storeId, string memoryId, CancellationToken ct = default)
    {
        try
        {
            await client.Beta.MemoryStores.Memories.Delete(memoryId, new MemoryDeleteParams { MemoryStoreID = storeId }, ct);
        }
        catch (AnthropicNotFoundException)
        {
            // Already deleted: the goal is reached.
        }
    }

    private static StoredFile ToFile(BetaManagedAgentsMemory memory, string? knownContent = null) =>
        new(memory.ID, memory.Path, memory.Content ?? knownContent ?? "", memory.ContentSha256);
}
