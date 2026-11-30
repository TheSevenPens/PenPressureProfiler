using StreamDeckPlugin.Actions;
using StreamDeckPlugin.AppLink;
using StreamDeckPlugin.StreamDeck;

// Entry point. Stream Deck launches this exe (manifest CodePathWin) with its
// connection arguments; the plugin runs until Stream Deck closes the socket.

StreamDeckConnection sd;
try
{
    sd = StreamDeckConnection.FromArgs(args);
}
catch (ArgumentException ex)
{
    Console.Error.WriteLine(ex.Message);
    return 1;
}

// bin\PenPressureProfiler.StreamDeck.exe → the .sdPlugin folder
var pluginDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, ".."));

await using var app = new AppControlClient(PenPressureActions.DefaultPort);
_ = new PenPressureActions(sd, app, pluginDir);
app.Start();   // global settings may switch the port once they arrive

try
{
    await sd.RunAsync();
}
finally
{
    await sd.DisposeAsync();
}
return 0;
