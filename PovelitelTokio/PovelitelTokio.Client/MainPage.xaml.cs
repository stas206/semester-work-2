using System.Net.Sockets;
using System.Text.RegularExpressions;
using Microsoft.Maui.Controls.Shapes;
using XProtocol;
using WinBrush = Microsoft.UI.Xaml.Media.SolidColorBrush;

namespace PovelitelTokio.Client;

public partial class MainPage : ContentPage
{
    private const string DefaultHost = "127.0.0.1";
    private const int DefaultPort = 5000;
    private const double TwoColumnBreakpoint = 780;

    // Латиница до '@', после '@' домен с точкой (например: user@mail.ru), без пробелов
    private static readonly Regex EmailRegex = new(
        @"^[A-Za-z0-9._%+-]+@[A-Za-z0-9-]+(?:\.[A-Za-z0-9-]+)*\.[A-Za-z]{2,}$",
        RegexOptions.Compiled);

    private TcpClient? _tcpClient;
    private NetworkStream? _stream;
    private CancellationTokenSource? _cts;
    private readonly SemaphoreSlim _sendLock = new(1, 1);

    private readonly HashSet<int> _keepIndices = new();
    private GameStateDto _lastState = new();
    private bool? _isTwoColumnLayout;
    private bool _manualDisconnect;

    private string _myNickname = string.Empty;
    private string _myEmail = string.Empty;

    public MainPage()
    {
        InitializeComponent();
        SizeChanged += (_, _) => ApplyResponsiveLayout(Width);
        ApplyResponsiveLayout(Width);
    }

    private void OnEntryHandlerChanged(object? sender, EventArgs e)
    {
        if (sender is Entry entry && entry.Handler?.PlatformView is Microsoft.UI.Xaml.Controls.TextBox textBox)
        {
            textBox.BorderThickness = new Microsoft.UI.Xaml.Thickness(0);
            textBox.Background = new WinBrush(Microsoft.UI.Colors.Transparent);
            textBox.Foreground = new WinBrush(Windows.UI.Color.FromArgb(255, 30, 36, 59));
            textBox.SelectionHighlightColor = new WinBrush(Windows.UI.Color.FromArgb(90, 70, 43, 112));
        }
    }

    private void ApplyResponsiveLayout(double width)
    {
        if (width <= 0)
            return;

        bool useTwoColumns = width >= TwoColumnBreakpoint;
        if (_isTwoColumnLayout == useTwoColumns)
            return;

        _isTwoColumnLayout = useTwoColumns;

        BoardGrid.ColumnDefinitions.Clear();
        BoardGrid.RowDefinitions.Clear();

        if (useTwoColumns)
        {
            BoardGrid.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(0.95, GridUnitType.Star)));
            BoardGrid.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(1.35, GridUnitType.Star)));
            BoardGrid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));

            Grid.SetColumn(PlayersPanel, 0);
            Grid.SetRow(PlayersPanel, 0);

            Grid.SetColumn(GameplayPanel, 1);
            Grid.SetRow(GameplayPanel, 0);
        }
        else
        {
            BoardGrid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
            BoardGrid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            BoardGrid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));

            Grid.SetColumn(PlayersPanel, 0);
            Grid.SetRow(PlayersPanel, 0);

            Grid.SetColumn(GameplayPanel, 0);
            Grid.SetRow(GameplayPanel, 1);
        }
    }

    private void ShowStatus(string message, bool isError)
    {
        StatusLabel.Text = message;
        StatusLabel.TextColor = isError ? Color.FromArgb("#B91C1C") : Color.FromArgb("#462b70");
        StatusLabel.IsVisible = true;
    }

    private static bool IsValidEmail(string email)
    {
        if (string.IsNullOrWhiteSpace(email) || email.Any(char.IsWhiteSpace))
            return false;

        return EmailRegex.IsMatch(email);
    }

    private async void OnConnectClicked(object? sender, EventArgs e)
    {
        await TryConnectAndJoinAsync();
    }

    private async void OnBackToLoginClicked(object? sender, EventArgs e)
    {
        await CleanupConnectionAsync(manual: true);
        SpectatorPanel.IsVisible = false;
        GamePanel.IsVisible = false;
        LoginPanel.IsVisible = true;
        ConnectButton.IsEnabled = true;
        StatusLabel.IsVisible = false;
    }

    private async Task TryConnectAndJoinAsync()
    {
        string nickname = NicknameEntry.Text?.Trim() ?? string.Empty;
        string email = EmailEntry.Text?.Trim() ?? string.Empty;

        if (string.IsNullOrWhiteSpace(nickname))
        {
            ShowStatus("Введите никнейм.", isError: true);
            return;
        }

        if (!IsValidEmail(email))
        {
            ShowStatus("Почта должна быть на латинице, без пробелов, с '@' и доменом вида name@domain.ru.", isError: true);
            return;
        }

        _myNickname = nickname;
        _myEmail = email;

        ConnectButton.IsEnabled = false;
        ShowStatus("Подключение...", isError: false);

        try
        {
            await CleanupConnectionAsync(manual: true);
            _manualDisconnect = false;
            _cts = new CancellationTokenSource();

            _tcpClient = new TcpClient();
            await _tcpClient.ConnectAsync(DefaultHost, DefaultPort, _cts.Token);
            _stream = _tcpClient.GetStream();

            var handshake = XPacket.Create(XPacketType.Handshake);
            handshake.SetValue(1, 2026);
            await SendPacketAsync(handshake, _cts.Token);

            var join = new JoinRequest { Nickname = nickname, Email = email };
            await SendPacketAsync(join.ToPacket(), _cts.Token);

            StatusLabel.IsVisible = false;
            _ = ListenLoopAsync(_cts.Token);
        }
        catch (Exception ex)
        {
            ConnectButton.IsEnabled = true;
            LoginPanel.IsVisible = true;
            SpectatorPanel.IsVisible = false;
            GamePanel.IsVisible = false;
            ShowStatus("Ошибка подключения: " + ex.Message, isError: true);
        }
    }

    private async Task CleanupConnectionAsync(bool manual = false)
    {
        if (manual)
            _manualDisconnect = true;

        try { _cts?.Cancel(); } catch { }
        try { _stream?.Dispose(); } catch { }
        try { _tcpClient?.Dispose(); } catch { }
        try { _cts?.Dispose(); } catch { }

        _stream = null;
        _tcpClient = null;
        _cts = null;

        await Task.CompletedTask;
    }

    private async Task ListenLoopAsync(CancellationToken ct)
    {
        bool disconnectedByServer = false;
        string? disconnectError = null;

        try
        {
            while (!ct.IsCancellationRequested && _stream != null)
            {
                XPacket? packet = await XPacket.ReadFromStreamAsync(_stream, ct);
                if (packet == null)
                {
                    disconnectedByServer = true;
                    break;
                }

                try
                {
                    XPacketType type = XPacketTypeManager.GetTypeFromPacket(packet);

                    if (type == XPacketType.GameState)
                    {
                        var state = GameStateDto.FromPacket(packet);
                        await MainThread.InvokeOnMainThreadAsync(() => ApplyGameState(state));
                    }
                    else if (type == XPacketType.GameOver)
                    {
                        var gameOver = GameOverDto.FromPacket(packet);
                        await MainThread.InvokeOnMainThreadAsync(() => ApplyGameOver(gameOver));
                    }
                }
                catch (Exception packetEx)
                {
                    await MainThread.InvokeOnMainThreadAsync(() =>
                    {
                        EventLabel.Text = "Ошибка обработки пакета сервера: " + packetEx.Message;
                    });
                }
            }
        }
        catch (OperationCanceledException)
        {
            if (!_manualDisconnect)
                disconnectedByServer = true;
        }
        catch (Exception ex)
        {
            disconnectedByServer = true;
            disconnectError = ex.Message;
        }
        finally
        {
            if (!_manualDisconnect && disconnectedByServer)
            {
                await MainThread.InvokeOnMainThreadAsync(() =>
                {
                    EventLabel.Text = disconnectError == null
                        ? "Сервер отключился."
                        : "Сервер отключился (" + disconnectError + ").";
                    RollButton.IsEnabled = false;
                    EndTurnButton.IsEnabled = false;
                    RefreshShopButton.IsEnabled = false;
                    RenderDice(_lastState, canToggleDice: false, animate: false);
                });
            }
        }
    }

    private PlayerStateDto? FindSelfPlayer(GameStateDto state)
    {
        if (!string.IsNullOrWhiteSpace(_myEmail))
        {
            var byEmail = state.Players.FirstOrDefault(p =>
                string.Equals(p.Email, _myEmail, StringComparison.OrdinalIgnoreCase));
            if (byEmail != null)
                return byEmail;
        }

        if (!string.IsNullOrWhiteSpace(_myNickname))
        {
            return state.Players.FirstOrDefault(p =>
                string.Equals(p.Nickname, _myNickname, StringComparison.OrdinalIgnoreCase));
        }

        return null;
    }

    private bool IsMyTurnNow(GameStateDto state)
    {
        if (state.IsSpectator || state.Phase != "PLAYING" || string.IsNullOrEmpty(state.CurrentTurnPlayerId))
            return false;

        var me = FindSelfPlayer(state);
        return me != null && me.IsAlive && me.Id == state.CurrentTurnPlayerId;
    }

    private void ApplyGameState(GameStateDto state)
    {
        bool diceChanged = state.LastEventText != _lastState.LastEventText;
        _lastState = state;

        // Началась новая партия (или комната ждёт игроков) — скрываем
        // баннер победы прошлой игры.
        if (state.Phase != "FINISHED")
        {
            GameOverBanner.IsVisible = false;
        }

        if (state.IsSpectator)
        {
            LoginPanel.IsVisible = false;
            GamePanel.IsVisible = false;
            SpectatorPanel.IsVisible = true;

            SpectatorReasonLabel.Text = string.IsNullOrWhiteSpace(state.RoomNotice)
                ? "Комната уже заполнена (максимум 4 игрока)."
                : state.RoomNotice;

            string phaseText = state.Phase == "PLAYING"
                ? "Идёт партия"
                : state.Phase == "FINISHED"
                    ? "Партия завершена"
                    : "Ожидание игроков";

            SpectatorRoomInfoLabel.Text = $"Статус: {phaseText} • Игроков за столом: {state.Players.Count}/{state.MaxPlayers}";

            SpectatorPlayersContainer.Children.Clear();
            foreach (var p in state.Players)
            {
                SpectatorPlayersContainer.Children.Add(new Label
                {
                    Text = $"• {p.Nickname} — {p.VictoryPoints}/20 ОП, {p.Health}/10 HP, {p.Energy} ⚡",
                    FontSize = 13,
                    TextColor = Color.FromArgb("#1E243B")
                });
            }

            return;
        }

        SpectatorPanel.IsVisible = false;
        LoginPanel.IsVisible = false;
        GamePanel.IsVisible = true;
        ApplyResponsiveLayout(Width);

        if (state.Dice.Count == 0 || state.RollsLeftInTurn == 3)
        {
            _keepIndices.Clear();
        }

        string currentTurnName = state.Players.FirstOrDefault(p => p.Id == state.CurrentTurnPlayerId)?.Nickname ?? "-";
        PhaseLabel.Text = state.Phase == "WAITING_PLAYERS"
            ? $"Ожидание игроков ({state.Players.Count}/{state.MaxPlayers}) — нужно 4 игрока для старта"
            : state.Phase == "FINISHED"
                ? "Партия завершена"
                : $"Активный ход: {currentTurnName}";

        EventLabel.Text = string.IsNullOrWhiteSpace(state.LastEventText)
            ? string.Empty
            : "Последнее событие: " + state.LastEventText;
        TurnInfoLabel.Text = $"Бросков осталось: {state.RollsLeftInTurn} из 3";
        ShopTitleLabel.Text = $"Рынок карт (в колоде: {state.ShopDeckCount})";

        bool isMyTurn = IsMyTurnNow(state);
        bool canToggleDice = isMyTurn && state.RollsLeftInTurn > 0;

        RollButton.IsEnabled = isMyTurn && state.RollsLeftInTurn > 0;
        EndTurnButton.IsEnabled = isMyTurn && state.Dice.Count > 0;

        var me = FindSelfPlayer(state);
        RenderPlayers(state, me?.Id);
        RenderDice(state, canToggleDice, animate: diceChanged);
        RenderShop(state, isMyTurn);
    }

    private void RenderPlayers(GameStateDto state, string? selfPlayerId)
    {
        PlayersContainer.Children.Clear();

        foreach (var p in state.Players)
        {
            bool isTurn = state.Phase == "PLAYING" && p.Id == state.CurrentTurnPlayerId;
            bool isMe = !string.IsNullOrEmpty(selfPlayerId) && p.Id == selfPlayerId;
            string meTag = isMe ? "  •  ВЫ" : string.Empty;
            string tokyoTag = p.IsInTokyo ? "  •  В ТОКИО" : string.Empty;
            string turnTag = isTurn ? "  •  ХОД" : string.Empty;
            string aliveTag = p.IsAlive ? string.Empty : "  •  ВЫБЫЛ";
            string ownedText = p.OwnedCards.Count > 0
                ? string.Join(", ", p.OwnedCards.Select(c => c.Name))
                : "нет";

            var card = new Border
            {
                Padding = 12,
                HorizontalOptions = LayoutOptions.Fill,
                Stroke = isTurn
                    ? Color.FromArgb("#462b70")
                    : p.IsInTokyo
                        ? Color.FromArgb("#D95D24")
                        : Color.FromArgb("#C9B59F"),
                StrokeThickness = isTurn || p.IsInTokyo ? 2 : 1.5,
                BackgroundColor = p.IsAlive ? Color.FromArgb("#FBF5EE") : Color.FromArgb("#F2E8DD"),
                StrokeShape = new RoundRectangle { CornerRadius = 12 },
                Content = new VerticalStackLayout
                {
                    Spacing = 4,
                    Children =
                    {
                        new Label
                        {
                            Text = $"{p.Nickname}{meTag}{tokyoTag}{turnTag}{aliveTag}",
                            FontSize = 15,
                            FontAttributes = FontAttributes.Bold,
                            TextColor = p.IsAlive ? Color.FromArgb("#1E243B") : Color.FromArgb("#7A6E63"),
                            LineBreakMode = LineBreakMode.WordWrap
                        },
                        new Label
                        {
                            Text = p.Email,
                            FontSize = 12,
                            TextColor = Color.FromArgb("#6E6259"),
                            LineBreakMode = LineBreakMode.CharacterWrap
                        },
                        new Label
                        {
                            Text = $"🏆 {p.VictoryPoints}/20 ОП   ❤️ {p.Health}/10 HP   ⚡ {p.Energy}",
                            FontSize = 13,
                            FontAttributes = FontAttributes.Bold,
                            TextColor = Color.FromArgb("#462b70"),
                            LineBreakMode = LineBreakMode.WordWrap
                        },
                        new Label
                        {
                            Text = $"Карты: {ownedText}",
                            FontSize = 12,
                            TextColor = Color.FromArgb("#6E6259"),
                            LineBreakMode = LineBreakMode.WordWrap
                        }
                    }
                }
            };

            PlayersContainer.Children.Add(card);
        }
    }

    private void RenderDice(GameStateDto state, bool canToggleDice, bool animate)
    {
        DiceContainer.Children.Clear();

        int columns = 3;
        int rows = Math.Max(1, (int)Math.Ceiling(state.Dice.Count / (double)columns));

        var grid = new Grid
        {
            ColumnSpacing = 8,
            RowSpacing = 8,
            Margin = new Microsoft.Maui.Thickness(0, 4, 0, 4),
            HorizontalOptions = LayoutOptions.Fill
        };

        for (int c = 0; c < columns; c++)
            grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));

        for (int r = 0; r < rows; r++)
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));

        for (int i = 0; i < state.Dice.Count; i++)
        {
            int index = i;
            var die = state.Dice[i];
            bool kept = _keepIndices.Contains(index);
            Color textColor = kept ? Color.FromArgb("#FFFDF9") : Color.FromArgb("#1E243B");

            var dieTile = new Border
            {
                HorizontalOptions = LayoutOptions.Fill,
                HeightRequest = 84,
                Padding = new Microsoft.Maui.Thickness(8, 8),
                Opacity = canToggleDice ? 1.0 : 0.65,
                BackgroundColor = kept ? Color.FromArgb("#D95D24") : Color.FromArgb("#E5D2BC"),
                Stroke = kept ? Color.FromArgb("#B54716") : Color.FromArgb("#C9B59F"),
                StrokeThickness = 1.5,
                StrokeShape = new RoundRectangle { CornerRadius = 12 },
                Content = new VerticalStackLayout
                {
                    Spacing = 4,
                    HorizontalOptions = LayoutOptions.Center,
                    VerticalOptions = LayoutOptions.Center,
                    Children =
                    {
                        new Label
                        {
                            Text = FormatFace(die.Face),
                            FontSize = 13,
                            FontAttributes = FontAttributes.Bold,
                            TextColor = textColor,
                            HorizontalOptions = LayoutOptions.Center,
                            HorizontalTextAlignment = TextAlignment.Center
                        },
                        new Label
                        {
                            Text = kept ? "[ЗАФИКСИР.]" : "[ПЕРЕБРОСИТЬ]",
                            FontSize = 10,
                            FontAttributes = FontAttributes.Bold,
                            TextColor = textColor,
                            HorizontalOptions = LayoutOptions.Center,
                            HorizontalTextAlignment = TextAlignment.Center
                        }
                    }
                }
            };

            if (canToggleDice)
            {
                var tap = new TapGestureRecognizer();
                tap.Tapped += (_, _) =>
                {
                    if (!IsMyTurnNow(_lastState) || _lastState.RollsLeftInTurn <= 0)
                        return;

                    if (_keepIndices.Contains(index))
                        _keepIndices.Remove(index);
                    else
                        _keepIndices.Add(index);

                    RenderDice(_lastState, canToggleDice: true, animate: false);
                };
                dieTile.GestureRecognizers.Add(tap);
            }

            Grid.SetRow(dieTile, i / columns);
            Grid.SetColumn(dieTile, i % columns);
            grid.Children.Add(dieTile);

            if (animate)
                _ = AnimateDieAsync(dieTile);
        }

        DiceContainer.Children.Add(grid);
    }

    private void RenderShop(GameStateDto state, bool canAct)
    {
        ShopContainer.Children.Clear();
        RefreshShopButton.IsEnabled = canAct && state.Dice.Count > 0;

        foreach (var card in state.ShopCards)
        {
            bool isKeep = string.Equals(card.Type, "KEEP", StringComparison.OrdinalIgnoreCase);
            string typeRu = isKeep ? "ОСТАВЬТЕ" : "СБРОСЬТЕ";

            var buyBtn = new Button
            {
                Text = $"Купить за {card.Cost} ⚡",
                IsEnabled = canAct && state.Dice.Count > 0,
                BackgroundColor = Color.FromArgb("#D95D24"),
                TextColor = Color.FromArgb("#FFFDF9"),
                FontAttributes = FontAttributes.Bold,
                CornerRadius = 16,
                Padding = new Microsoft.Maui.Thickness(14, 6),
                HorizontalOptions = LayoutOptions.Start
            };

            string cardId = card.Id;
            buyBtn.Clicked += async (_, _) =>
            {
                var action = new PlayerActionRequest
                {
                    ActionType = "BUY_CARD",
                    CardId = cardId
                };
                await SendPacketAsync(action.ToPacket(), _cts?.Token ?? CancellationToken.None);
            };

            var cardBorder = new Border
            {
                Padding = 12,
                HorizontalOptions = LayoutOptions.Fill,
                Stroke = isKeep ? Color.FromArgb("#462b70") : Color.FromArgb("#C9B59F"),
                StrokeThickness = isKeep ? 2 : 1.5,
                BackgroundColor = Color.FromArgb("#FBF5EE"),
                StrokeShape = new RoundRectangle { CornerRadius = 12 },
                Content = new VerticalStackLayout
                {
                    Spacing = 4,
                    Children =
                    {
                        new Label
                        {
                            Text = $"{card.Name}  •  {typeRu}  •  {card.Cost} ⚡",
                            FontSize = 14,
                            FontAttributes = FontAttributes.Bold,
                            TextColor = Color.FromArgb("#1E243B"),
                            LineBreakMode = LineBreakMode.WordWrap
                        },
                        new Label
                        {
                            Text = card.Description,
                            FontSize = 13,
                            TextColor = Color.FromArgb("#6E6259"),
                            LineBreakMode = LineBreakMode.WordWrap
                        },
                        buyBtn
                    }
                }
            };

            ShopContainer.Children.Add(cardBorder);
        }
    }

    private static async Task AnimateDieAsync(View view)
    {
        try
        {
            await view.FadeToAsync(0.75, 80, Easing.CubicOut);
            await view.FadeToAsync(1.0, 90, Easing.CubicIn);
        }
        catch { }
    }

    private async void ApplyGameOver(GameOverDto gameOver)
    {
        GameOverLabel.Text = $"ПОБЕДИТЕЛЬ: {gameOver.WinnerNickname} ({gameOver.WinnerEmail})\n{gameOver.Reason}\nПартия окончена.";
        GameOverBanner.Opacity = 0;
        GameOverBanner.Scale = 0.9;
        GameOverBanner.IsVisible = true;

        RollButton.IsEnabled = false;
        EndTurnButton.IsEnabled = false;
        RefreshShopButton.IsEnabled = false;

        await Task.WhenAll(
            GameOverBanner.FadeToAsync(1.0, 350, Easing.CubicOut),
            GameOverBanner.ScaleToAsync(1.0, 350, Easing.SpringOut)
        );
    }

    private async void OnRollClicked(object? sender, EventArgs e)
    {
        try
        {
            var action = new PlayerActionRequest
            {
                ActionType = "ROLL",
                KeepIndices = _keepIndices.ToList()
            };
            await SendPacketAsync(action.ToPacket(), _cts?.Token ?? CancellationToken.None);
        }
        catch (Exception ex)
        {
            EventLabel.Text = "Ошибка при броске кубиков: " + ex.Message;
        }
    }

    private async void OnRefreshShopClicked(object? sender, EventArgs e)
    {
        try
        {
            var action = new PlayerActionRequest
            {
                ActionType = "REFRESH_SHOP"
            };
            await SendPacketAsync(action.ToPacket(), _cts?.Token ?? CancellationToken.None);
        }
        catch (Exception ex)
        {
            EventLabel.Text = "Ошибка обновления рынка: " + ex.Message;
        }
    }

    private async void OnEndTurnClicked(object? sender, EventArgs e)
    {
        try
        {
            var action = new PlayerActionRequest
            {
                ActionType = "END_TURN",
                KeepIndices = _keepIndices.ToList()
            };
            await SendPacketAsync(action.ToPacket(), _cts?.Token ?? CancellationToken.None);
        }
        catch (Exception ex)
        {
            EventLabel.Text = "Ошибка завершения хода: " + ex.Message;
        }
    }

    private async Task SendPacketAsync(XPacket packet, CancellationToken ct)
    {
        if (_stream == null)
            return;

        await _sendLock.WaitAsync(ct);
        try
        {
            await XPacket.WriteToStreamAsync(_stream, packet, encrypt: true, ct);
        }
        catch (Exception ex)
        {
            await MainThread.InvokeOnMainThreadAsync(() =>
            {
                EventLabel.Text = "Ошибка отправки (сервер недоступен): " + ex.Message;
            });
        }
        finally
        {
            _sendLock.Release();
        }
    }

    private static string FormatFace(string face) => face switch
    {
        "VP1" => "1 ОП",
        "VP2" => "2 ОП",
        "VP3" => "3 ОП",
        "ATTACK" => "АТАКА",
        "HEAL" => "ЛЕЧЕНИЕ",
        "ENERGY" => "ЭНЕРГИЯ",
        _ => face
    };
}