using ReliableChatServer.DemoClient;

var hubUrl = Environment.GetEnvironmentVariable("CHAT_HUB_URL")
    ?? "https://localhost:5001/hubs/chat";

var accessToken = Environment.GetEnvironmentVariable("CHAT_ACCESS_TOKEN");

if (string.IsNullOrWhiteSpace(accessToken))
{
    Console.WriteLine("Please configure CHAT_ACCESS_TOKEN first.");
    return;
}

await using var client = new ReliableChatClient(hubUrl, accessToken);

client.MessageReceived += message =>
{
    Console.WriteLine(
        $"Room: {message.RoomId} | Sequence: {message.SequenceNumber} | " +
        $"{message.SenderUsername}: {message.Content}");
};

client.ConnectionClosed += exception =>
{
    Console.WriteLine($"Connection closed: {exception?.Message}");
};

while (true)
{
    try
    {
        await client.StartAsync();
        break;
    }
    catch (Exception ex)
    {
        Console.WriteLine($"Connection failed: {ex.Message}");
        Console.WriteLine("Retrying in 5 seconds...");
        await Task.Delay(TimeSpan.FromSeconds(5));
    }
}
Console.WriteLine("Connected to Reliable Chat Server.");

Console.Write("Enter Room ID: ");

if (!Guid.TryParse(Console.ReadLine(), out var roomId))
{
    Console.WriteLine("Invalid Room ID.");
    return;
}

await client.JoinRoomAsync(roomId);

Console.WriteLine("Joined room. Press Enter to disconnect and exit.");

Console.ReadLine();

await client.StopAsync();