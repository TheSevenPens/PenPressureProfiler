using System.Text.Json.Nodes;

namespace PenPressureProfiler.RemoteControl;

/// <summary>
/// The app side of the remote-control protocol. <see cref="ControlServer"/>
/// knows nothing about the app; it calls this to describe the app, run
/// commands and read state, and listens to <see cref="StateChanged"/> to push
/// state to every connected client.
/// </summary>
/// <remarks>
/// The server calls <see cref="ExecuteAsync"/> and <see cref="GetStateAsync"/>
/// from thread-pool threads; an implementation that touches UI must marshal
/// onto the UI thread itself. <see cref="StateChanged"/> may be raised on any
/// thread.
/// </remarks>
public interface IControlHandler
{
    ControlAppInfo Info { get; }

    Task<ControlResult> ExecuteAsync(ControlCommand command);

    /// <summary>The current state, without "type" (the server adds it).</summary>
    Task<JsonObject> GetStateAsync();

    /// <summary>Raised with the new state whenever it changes. Raising it with an
    /// unchanged state is harmless: the server drops duplicates.</summary>
    event EventHandler<JsonObject>? StateChanged;
}
