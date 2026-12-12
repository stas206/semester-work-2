namespace XProtocol;

public enum XPacketType
{
    Unknown = 0,
    Handshake = 1,
    Join = 2,
    GameState = 3,
    PlayerAction = 4,
    GameOver = 5
}