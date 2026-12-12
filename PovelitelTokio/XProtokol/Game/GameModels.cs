using System.Text.Json;

namespace XProtocol;

public sealed class JoinRequest
{
    public string Nickname { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;

    public XPacket ToPacket()
    {
        var packet = XPacket.Create(XPacketType.Join);
        packet.SetString(1, Nickname);
        packet.SetString(2, Email);
        return packet;
    }

    public static JoinRequest FromPacket(XPacket packet) => new()
    {
        Nickname = packet.HasField(1) ? packet.GetString(1) : string.Empty,
        Email = packet.HasField(2) ? packet.GetString(2) : string.Empty
    };
}

public sealed class PlayerActionRequest
{
    // "ROLL", "BUY_CARD", "REFRESH_SHOP", "END_TURN"
    public string ActionType { get; set; } = "ROLL";
    public List<int> KeepIndices { get; set; } = new();
    public string? CardId { get; set; }

    public XPacket ToPacket()
    {
        var packet = XPacket.Create(XPacketType.PlayerAction);
        packet.SetString(1, JsonSerializer.Serialize(this));
        return packet;
    }

    public static PlayerActionRequest FromPacket(XPacket packet)
    {
        if (!packet.HasField(1))
            return new PlayerActionRequest();

        return JsonSerializer.Deserialize<PlayerActionRequest>(packet.GetString(1))
               ?? new PlayerActionRequest();
    }
}

public sealed class SpecialCardDto
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public int Cost { get; set; }
    // "KEEP" (ОСТАВЬТЕ) или "DISCARD" (СБРОСЬТЕ)
    public string Type { get; set; } = "DISCARD";
    // "VP_BOOST", "HEAL_BOOST", "ATTACK_BOOST", "TOKYO_ENTRY_VP"
    public string EffectType { get; set; } = "VP_BOOST";
    public int EffectValue { get; set; } = 1;
    public string Description { get; set; } = string.Empty;
}

public sealed class PlayerStateDto
{
    public string Id { get; set; } = string.Empty;
    public string Nickname { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public int VictoryPoints { get; set; }
    public int Health { get; set; } = 10;
    public int Energy { get; set; }
    public bool IsInTokyo { get; set; }
    public bool IsAlive { get; set; } = true;
    public bool IsConnected { get; set; } = true;
    public List<SpecialCardDto> OwnedCards { get; set; } = new();
}

public sealed class DiceDto
{
    // "VP1", "VP2", "VP3", "ATTACK", "HEAL", "ENERGY"
    public string Face { get; set; } = "VP1";
    public bool IsKept { get; set; }
}

public sealed class GameStateDto
{
    public string Phase { get; set; } = "WAITING_PLAYERS"; // WAITING_PLAYERS, PLAYING, FINISHED
    public int MaxPlayers { get; set; } = 4;
    public string CurrentTurnPlayerId { get; set; } = string.Empty;
    public int RollsLeftInTurn { get; set; } = 3;
    public string TokyoPlayerId { get; set; } = string.Empty;
    public string LastEventText { get; set; } = "Ожидание подключения 4 игроков...";
    public int ShopDeckCount { get; set; }
    public bool IsSpectator { get; set; }
    public string RoomNotice { get; set; } = string.Empty;
    public List<SpecialCardDto> ShopCards { get; set; } = new();
    public List<PlayerStateDto> Players { get; set; } = new();
    public List<DiceDto> Dice { get; set; } = new();

    public XPacket ToPacket()
    {
        var packet = XPacket.Create(XPacketType.GameState);
        packet.SetString(1, JsonSerializer.Serialize(this));
        return packet;
    }

    public static GameStateDto FromPacket(XPacket packet)
    {
        if (!packet.HasField(1))
            return new GameStateDto();

        return JsonSerializer.Deserialize<GameStateDto>(packet.GetString(1))
               ?? new GameStateDto();
    }
}

public sealed class GameOverDto
{
    public string WinnerId { get; set; } = string.Empty;
    public string WinnerNickname { get; set; } = string.Empty;
    public string WinnerEmail { get; set; } = string.Empty;
    public string Reason { get; set; } = string.Empty;

    public XPacket ToPacket()
    {
        var packet = XPacket.Create(XPacketType.GameOver);
        packet.SetString(1, JsonSerializer.Serialize(this));
        return packet;
    }

    public static GameOverDto FromPacket(XPacket packet)
    {
        if (!packet.HasField(1))
            return new GameOverDto();

        return JsonSerializer.Deserialize<GameOverDto>(packet.GetString(1))
               ?? new GameOverDto();
    }
}