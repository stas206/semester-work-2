using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using PovelitelTokioServer;
using XProtocol;

const int Port = 5000;

var engine = new TokyoGameEngine();
var clients = new ConcurrentDictionary<string, ClientSession>();
var sendLock = new SemaphoreSlim(1, 1);

using var cts = new CancellationTokenSource();

Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cts.Cancel();
};

var listener = new TcpListener(IPAddress.Any, Port);
listener.Start();
Console.WriteLine("[Server] Tcp сервер запущен на порту " + Port + ". Ждем 4 игроков...");

try
{
    while (!cts.Token.IsCancellationRequested)
    {
        TcpClient tcpClient = await listener.AcceptTcpClientAsync(cts.Token);
        _ = HandleClientAsync(tcpClient, cts.Token);
    }
}
catch (OperationCanceledException)
{
}
finally
{
    listener.Stop();
    Console.WriteLine("[Server] Сервер остановлен");
}

async Task HandleClientAsync(TcpClient tcpClient, CancellationToken ct)
{
    string sessionId = Guid.NewGuid().ToString("N")[..8];
    string? registeredPlayerId = null;

    using (tcpClient)
    {
        NetworkStream stream = tcpClient.GetStream();
        var session = new ClientSession(sessionId, stream);
        clients[sessionId] = session;

        Console.WriteLine("[Server] Клиент присоединился: " + sessionId);

        try
        {
            while (!ct.IsCancellationRequested)
            {
                XPacket? packet = await XPacket.ReadFromStreamAsync(stream, ct);
                if (packet == null)
                    break;

                XPacketType packetType = XPacketTypeManager.GetTypeFromPacket(packet);

                switch (packetType)
                {
                    case XPacketType.Handshake:
                    {
                        var ack = XPacket.Create(XPacketType.Handshake);
                        ack.SetValue(1, 2026);
                        await session.SendAsync(ack, sendLock, ct);
                        break;
                    }

                    case XPacketType.Join:
                    {
                        var join = JoinRequest.FromPacket(packet);
                        JoinResult joinResult = engine.RegisterJoin(sessionId, join.Nickname, join.Email);

                        if (joinResult.EnteredGame)
                        {
                            registeredPlayerId = joinResult.PlayerId;
                            session.PlayerId = registeredPlayerId;
                            Console.WriteLine("[Server] Player joined: " + join.Nickname + " (" + join.Email + ") -> Id=" + registeredPlayerId);
                        }
                        else
                        {
                            Console.WriteLine("[Server] Клиент-наблюдатель (только просмотр счёта): " + join.Nickname + " (" + joinResult.Message + ")");
                        }

                        await BroadcastStateAndGameOverAsync(ct);
                        break;
                    }

                    case XPacketType.PlayerAction:
                    {
                        if (registeredPlayerId == null)
                            break;

                        var action = PlayerActionRequest.FromPacket(packet);
                        ActionResult actionResult = engine.HandleAction(registeredPlayerId, action);
                        if (!actionResult.Ok)
                        {
                            Console.WriteLine("[Server] Действие отклонено (" + registeredPlayerId + "): " + actionResult.Error);
                            break;
                        }

                        await BroadcastStateAndGameOverAsync(ct);
                        break;
                    }
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Console.WriteLine("[Server] Session " + sessionId + " error: " + ex.Message);
        }
        finally
        {
            clients.TryRemove(sessionId, out _);
            engine.RemoveSession(sessionId, registeredPlayerId);
            await BroadcastStateAndGameOverAsync(CancellationToken.None);
            Console.WriteLine("[Server] Клиент отключился: " + sessionId);
        }
    }
}

async Task BroadcastStateAndGameOverAsync(CancellationToken ct)
{
    var gameOverPacket = (engine.Phase == "FINISHED" && engine.GameOverInfo != null)
        ? engine.GameOverInfo.ToPacket()
        : null;

    foreach (var kvp in clients)
    {
        var session = kvp.Value;
        var statePacket = engine.GetSnapshotForSession(session.SessionId).ToPacket();

        try
        {
            await session.SendAsync(statePacket, sendLock, ct);
            if (gameOverPacket != null && session.PlayerId != null)
            {
                await session.SendAsync(gameOverPacket, sendLock, ct);
            }
        }
        catch
        {
        }
    }
}

sealed class ClientSession(string id, NetworkStream stream)
{
    public string SessionId { get; } = id;
    public string? PlayerId { get; set; }

    public async Task SendAsync(XPacket packet, SemaphoreSlim gate, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            await XPacket.WriteToStreamAsync(stream, packet, encrypt: true, ct);
        }
        finally
        {
            gate.Release();
        }
    }
}