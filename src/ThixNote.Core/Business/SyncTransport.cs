using MatCloud.Contract;

namespace ThixNote.Core.Business;

/// <summary>
/// What the items of <see cref="NoteSync"/> travel through (docs/MATNOTE-CLIENT.md section 2): MatCloud's general sync (<see cref="CloudTransport"/>) or
/// MatNote's API for apps (<see cref="MatNoteTransport"/>), which translates MatNote's notes and folders into the same items. Errors are
/// <see cref="CloudException"/>s (401 signs the library out, 403 waits) or the failures of the network, as the loop of <see cref="SyncService"/> knows them.
/// </summary>
internal interface ISyncTransport : IDisposable
{
    /// <summary>The changes above a revision, oldest first.</summary>
    Task<SyncChangeSet> GetChangesAsync(long since, int limit, CancellationToken cancellationToken);

    /// <summary>Local changes; for each item: applied, or the state of the server that was there already.</summary>
    Task<SyncPushResponse> PushAsync(SyncPushRequest request, CancellationToken cancellationToken);

    /// <summary>Waits until something above the revision changed, or a while (a cancelled token ends the wait at once).</summary>
    Task WaitAsync(long revision, int seconds, CancellationToken cancellationToken);

    /// <summary>The server forgets this device.</summary>
    Task LogoutAsync(CancellationToken cancellationToken);
}

/// <summary>MatCloud's general sync of app <c>note</c>, as ThixNote has always used it.</summary>
internal sealed class CloudTransport(MatCloudClient client) : ISyncTransport
{
    public Task<SyncChangeSet> GetChangesAsync(long since, int limit, CancellationToken cancellationToken) => client.GetChangesAsync(since, limit, cancellationToken);

    public Task<SyncPushResponse> PushAsync(SyncPushRequest request, CancellationToken cancellationToken) => client.PushAsync(request, cancellationToken);

    public Task WaitAsync(long revision, int seconds, CancellationToken cancellationToken) => client.WaitAsync(revision, seconds, cancellationToken);

    public Task LogoutAsync(CancellationToken cancellationToken) => client.LogoutAsync(cancellationToken);

    public void Dispose() => client.Dispose();
}
