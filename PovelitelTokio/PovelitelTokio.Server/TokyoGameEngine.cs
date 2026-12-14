using XProtocol;

namespace PovelitelTokioServer;

public sealed class ServerPlayer
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N")[..8];
    public string SessionId { get; set; } = string.Empty;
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

public sealed class JoinResult
{
    public bool EnteredGame { get; init; }
    public string PlayerId { get; init; } = string.Empty;
    public string Message { get; init; } = string.Empty;
}

public sealed class ActionResult
{
    public bool Ok { get; init; }
    public string Error { get; init; } = string.Empty;
}

public sealed class TokyoGameEngine
{
    public const int MaxPlayers = 4;
    private static readonly string[] DiceFaces = ["VP1", "VP2", "VP3", "ATTACK", "HEAL", "ENERGY"];
    private readonly Random _rng = new();
    private readonly object _lock = new();

    private readonly List<ServerPlayer> _players = new();

    // Причина отказа во входе для сессий, которым не дали войти (одинаковые никнейм или почта).
    private readonly Dictionary<string, string> _rejectionNotices = new();
    private readonly List<DiceDto> _dice = new();
    private readonly List<SpecialCardDto> _deck = new();
    private readonly List<SpecialCardDto> _discardPile = new();
    private readonly List<SpecialCardDto> _shopCards = new();

    private string _phase = "WAITING_PLAYERS";
    private int _currentTurnIndex;
    private int _rollsLeftInTurn = 3;
    private string _tokyoPlayerId = string.Empty;
    private string _lastEventText = "Ожидание подключения 4 игроков...";
    private GameOverDto? _gameOver;

    public string Phase => _phase;
    public GameOverDto? GameOverInfo => _gameOver;

    public JoinResult RegisterJoin(string sessionId, string nickname, string email)
    {
        lock (_lock)
        {
            string cleanNick = string.IsNullOrWhiteSpace(nickname) ? $"Monster_{_players.Count + 1}" : nickname.Trim();
            string cleanEmail = string.IsNullOrWhiteSpace(email) ? "player@tokyo.local" : email.Trim();

            var existing = _players.FirstOrDefault(p => p.SessionId == sessionId);
            if (existing != null)
            {
                return new JoinResult
                {
                    EnteredGame = true,
                    PlayerId = existing.Id,
                    Message = "Вы уже в игре."
                };
            }

            // Проверка на одинаковые никнеймы и почты: не даём войти двум игрокам
            // с одинаковым ником или с одинаковой почтой.
            if (_players.Any(p => string.Equals(p.Nickname, cleanNick, StringComparison.OrdinalIgnoreCase)))
            {
                string message = $"Никнейм \"{cleanNick}\" уже занят другим игроком. Придумайте другой ник.";
                _rejectionNotices[sessionId] = message;
                return new JoinResult
                {
                    EnteredGame = false,
                    Message = message
                };
            }

            if (_players.Any(p => string.Equals(p.Email, cleanEmail, StringComparison.OrdinalIgnoreCase)))
            {
                string message = $"Почта {cleanEmail} уже используется другим игроком. Введите другую почту.";
                _rejectionNotices[sessionId] = message;
                return new JoinResult
                {
                    EnteredGame = false,
                    Message = message
                };
            }

            if (_phase == "WAITING_PLAYERS" && _players.Count < MaxPlayers)
            {
                var player = CreateActivePlayer(sessionId, cleanNick, cleanEmail);
                _players.Add(player);

                if (_players.Count == MaxPlayers)
                {
                    StartMatchInternal();
                }

                return new JoinResult
                {
                    EnteredGame = true,
                    PlayerId = player.Id,
                    Message = "Вы вошли в игру."
                };
            }

            string reason = _phase == "PLAYING"
                ? "Игра уже идёт (4/4). Подключение игроков закрыто."
                : _phase == "FINISHED"
                    ? "Партия завершена. Подключение игроков закрыто."
                    : "Комната заполнена (4/4). Подключение игроков закрыто.";

            return new JoinResult
            {
                EnteredGame = false,
                Message = reason
            };
        }
    }

    public void RemoveSession(string sessionId, string? playerId)
    {
        lock (_lock)
        {
            _rejectionNotices.Remove(sessionId);

            int idx = !string.IsNullOrEmpty(playerId)
                ? _players.FindIndex(p => p.Id == playerId)
                : _players.FindIndex(p => p.SessionId == sessionId);

            if (idx < 0)
                return;

            var player = _players[idx];

            if (_phase == "FINISHED")
            {
                player.IsConnected = false;
                return;
            }

            bool wasCurrentTurn = _phase == "PLAYING" && idx == _currentTurnIndex;

            if (player.IsInTokyo)
            {
                player.IsInTokyo = false;
                if (_tokyoPlayerId == player.Id)
                    _tokyoPlayerId = string.Empty;
            }

            _players.RemoveAt(idx);
            _lastEventText = $"{player.Nickname} вышел из игры.";

            if (_players.Count == 0)
            {
                _phase = "WAITING_PLAYERS";
                _currentTurnIndex = 0;
                _rollsLeftInTurn = 3;
                _dice.Clear();
                _gameOver = null;
                _tokyoPlayerId = string.Empty;
                _lastEventText = "Ожидание подключения 4 игроков...";
            }
            else
            {
                if (_currentTurnIndex >= _players.Count)
                {
                    _currentTurnIndex = 0;
                }
                else if (idx < _currentTurnIndex)
                {
                    _currentTurnIndex--;
                }

                if (_phase == "PLAYING")
                {
                    CheckWinConditionInternal();
                    if (_phase == "PLAYING" && wasCurrentTurn)
                    {
                        _rollsLeftInTurn = 3;
                        _dice.Clear();
                    }
                }
            }

        }
    }

    private static ServerPlayer CreateActivePlayer(string sessionId, string nickname, string email) => new()
    {
        SessionId = sessionId,
        Nickname = nickname,
        Email = email,
        VictoryPoints = 0,
        Health = 10,
        Energy = 0,
        IsInTokyo = false,
        IsAlive = true,
        IsConnected = true
    };

    public ActionResult HandleAction(string playerId, PlayerActionRequest action)
    {
        lock (_lock)
        {
            if (_phase != "PLAYING")
            {
                return new ActionResult
                {
                    Ok = false,
                    Error = "Сейчас нельзя совершать игровые действия."
                };
            }

            var current = CurrentTurnPlayer;
            if (current == null || current.Id != playerId || !current.IsAlive)
            {
                return new ActionResult
                {
                    Ok = false,
                    Error = "Сейчас не ваш ход."
                };
            }

            if (string.Equals(action.ActionType, "ROLL", StringComparison.OrdinalIgnoreCase))
            {
                if (_rollsLeftInTurn <= 0)
                {
                    return new ActionResult
                    {
                        Ok = false,
                        Error = "Лимит бросков (3 за ход) исчерпан."
                    };
                }

                bool isFirstRollInTurn = _rollsLeftInTurn == 3 && _dice.Count == 0;
                if (isFirstRollInTurn)
                {
                    _dice.Clear();
                    for (int i = 0; i < 6; i++)
                    {
                        _dice.Add(new DiceDto { Face = RollFace(), IsKept = false });
                    }
                }
                else
                {
                    var keepSet = new HashSet<int>(action.KeepIndices);
                    for (int i = 0; i < _dice.Count; i++)
                    {
                        bool keep = keepSet.Contains(i);
                        _dice[i].IsKept = keep;
                        if (!keep)
                        {
                            _dice[i].Face = RollFace();
                        }
                    }
                }

                _rollsLeftInTurn--;
                return new ActionResult { Ok = true };
            }

            if (string.Equals(action.ActionType, "BUY_CARD", StringComparison.OrdinalIgnoreCase))
            {
                if (_dice.Count == 0)
                {
                    return new ActionResult
                    {
                        Ok = false,
                        Error = "Сначала сделайте бросок кубиков."
                    };
                }

                if (string.IsNullOrWhiteSpace(action.CardId))
                {
                    return new ActionResult
                    {
                        Ok = false,
                        Error = "Не указана карта для покупки."
                    };
                }

                var card = _shopCards.FirstOrDefault(c => c.Id == action.CardId);
                if (card == null)
                {
                    return new ActionResult
                    {
                        Ok = false,
                        Error = "Карта не найдена на рынке."
                    };
                }

                if (current.Energy < card.Cost)
                {
                    return new ActionResult
                    {
                        Ok = false,
                        Error = $"Недостаточно энергии (нужно {card.Cost}, есть {current.Energy})."
                    };
                }

                current.Energy -= card.Cost;
                _shopCards.Remove(card);

                ApplyCardEffectInternal(current, card);

                var replacement = DrawCardInternal();
                if (replacement != null)
                {
                    _shopCards.Add(replacement);
                }

                CheckWinConditionInternal();
                return new ActionResult { Ok = true };
            }

            if (string.Equals(action.ActionType, "REFRESH_SHOP", StringComparison.OrdinalIgnoreCase))
            {
                if (_dice.Count == 0)
                {
                    return new ActionResult
                    {
                        Ok = false,
                        Error = "Сначала сделайте бросок кубиков."
                    };
                }

                const int refreshCost = 2;
                if (current.Energy < refreshCost)
                {
                    return new ActionResult
                    {
                        Ok = false,
                        Error = $"Нужно {refreshCost} энергии для обновления рынка."
                    };
                }

                current.Energy -= refreshCost;
                _discardPile.AddRange(_shopCards);
                _shopCards.Clear();

                for (int i = 0; i < 3; i++)
                {
                    var nextCard = DrawCardInternal();
                    if (nextCard != null)
                        _shopCards.Add(nextCard);
                }

                return new ActionResult { Ok = true };
            }

            if (string.Equals(action.ActionType, "END_TURN", StringComparison.OrdinalIgnoreCase))
            {
                if (_dice.Count == 0)
                {
                    return new ActionResult
                    {
                        Ok = false,
                        Error = "Сначала нужно хотя бы один раз бросить кубики."
                    };
                }

                string turnSummary = ResolveDiceAndBuildSummaryInternal(current);
                CheckWinConditionInternal();

                if (_phase == "PLAYING")
                {
                    AdvanceTurnInternal(applyTokyoStartBonus: true, turnSummary: turnSummary);
                }
                else
                {
                    _lastEventText = turnSummary;
                }

                return new ActionResult { Ok = true };
            }

            return new ActionResult
            {
                Ok = false,
                Error = $"Неизвестное действие: {action.ActionType}"
            };
        }
    }

    public GameStateDto GetSnapshotForSession(string sessionId)
    {
        lock (_lock)
        {
            bool isPlayer = _players.Any(p => p.SessionId == sessionId);
            if (!isPlayer)
            {
                // Если игроку отказали во входе (одинаковые никнейм или почта),
                // показываем ему причину отказа вместо общего текста наблюдателя.
                if (_rejectionNotices.TryGetValue(sessionId, out string? rejection))
                {
                    return BuildSnapshotInternal(isSpectator: true, roomNotice: rejection);
                }

                string notice = _phase == "PLAYING"
                    ? "Игра уже идёт. Доступен только просмотр счёта."
                    : _phase == "FINISHED"
                        ? "Партия завершена. Доступен только просмотр счёта."
                        : "Вы наблюдатель — доступен только просмотр счёта.";

                return BuildSnapshotInternal(isSpectator: true, roomNotice: notice);
            }

            return BuildSnapshotInternal(isSpectator: false, roomNotice: string.Empty);
        }
    }

    private GameStateDto BuildSnapshotInternal(bool isSpectator, string roomNotice) => new()
    {
        Phase = _phase,
        MaxPlayers = MaxPlayers,
        CurrentTurnPlayerId = CurrentTurnPlayer?.Id ?? string.Empty,
        RollsLeftInTurn = _rollsLeftInTurn,
        TokyoPlayerId = _tokyoPlayerId,
        LastEventText = _lastEventText,
        ShopDeckCount = _deck.Count,
        IsSpectator = isSpectator,
        RoomNotice = roomNotice,
        ShopCards = _shopCards.Select(CloneCard).ToList(),
        Players = _players.Select(p => new PlayerStateDto
        {
            Id = p.Id,
            Nickname = p.Nickname,
            Email = p.Email,
            VictoryPoints = p.VictoryPoints,
            Health = p.Health,
            Energy = p.Energy,
            IsInTokyo = p.IsInTokyo,
            IsAlive = p.IsAlive,
            IsConnected = p.IsConnected,
            OwnedCards = p.OwnedCards.Select(CloneCard).ToList()
        }).ToList(),
        Dice = _dice.Select(d => new DiceDto
        {
            Face = d.Face,
            IsKept = d.IsKept
        }).ToList()
    };

    private ServerPlayer? CurrentTurnPlayer =>
        _players.Count > 0 && _currentTurnIndex >= 0 && _currentTurnIndex < _players.Count
            ? _players[_currentTurnIndex]
            : null;

    private string RollFace() => DiceFaces[_rng.Next(DiceFaces.Length)];

    private void StartMatchInternal()
    {
        _phase = "PLAYING";
        _currentTurnIndex = 0;
        _rollsLeftInTurn = 3;
        _tokyoPlayerId = string.Empty;
        _dice.Clear();
        _gameOver = null;

        foreach (var p in _players)
        {
            p.VictoryPoints = 0;
            p.Health = 10;
            p.Energy = 0;
            p.IsInTokyo = false;
            p.IsAlive = true;
            p.OwnedCards.Clear();
        }

        InitDeckAndShopInternal();
        _lastEventText = "Матч начался. Завершите первый ход, чтобы увидеть сводку событий.";
    }

    private void InitDeckAndShopInternal()
    {
        _deck.Clear();
        _discardPile.Clear();
        _shopCards.Clear();

        var baseCards = BuildCardPool();
        Shuffle(baseCards);
        _deck.AddRange(baseCards);

        for (int i = 0; i < 3; i++)
        {
            var card = DrawCardInternal();
            if (card != null)
                _shopCards.Add(card);
        }
    }

    private SpecialCardDto? DrawCardInternal()
    {
        if (_deck.Count == 0)
        {
            if (_discardPile.Count == 0)
                return null;

            _deck.AddRange(_discardPile);
            _discardPile.Clear();
            Shuffle(_deck);
        }

        var card = _deck[0];
        _deck.RemoveAt(0);
        return card;
    }

    private void Shuffle(List<SpecialCardDto> list)
    {
        for (int i = list.Count - 1; i > 0; i--)
        {
            int j = _rng.Next(i + 1);
            (list[i], list[j]) = (list[j], list[i]);
        }
    }

    private void ApplyCardEffectInternal(ServerPlayer buyer, SpecialCardDto card)
    {
        switch (card.EffectType)
        {
            case "VP_BOOST":
                buyer.VictoryPoints += card.EffectValue;
                break;

            case "HEAL_BOOST":
                if (!buyer.IsInTokyo)
                {
                    buyer.Health = Math.Min(10, buyer.Health + card.EffectValue);
                }

                break;

            case "ATTACK_BOOST":
                if (!string.Equals(card.Type, "KEEP", StringComparison.OrdinalIgnoreCase))
                {
                    var targets = _players.Where(p => p.IsAlive && p.Id != buyer.Id && p.IsInTokyo != buyer.IsInTokyo)
                        .ToList();
                    foreach (var target in targets)
                    {
                        DamagePlayerInternal(target, buyer, card.EffectValue, new List<string>());
                    }
                }

                break;
        }

        if (string.Equals(card.Type, "KEEP", StringComparison.OrdinalIgnoreCase))
        {
            buyer.OwnedCards.Add(CloneCard(card));
        }
        else
        {
            _discardPile.Add(CloneCard(card));
        }
    }

    private string ResolveDiceAndBuildSummaryInternal(ServerPlayer active)
    {
        var events = new List<string>();

        foreach (var (face, baseVp) in new[] { ("VP1", 1), ("VP2", 2), ("VP3", 3) })
        {
            int count = _dice.Count(d => d.Face == face);
            if (count >= 3)
            {
                int gained = baseVp + (count - 3);
                active.VictoryPoints += gained;
                events.Add($"+{gained} ОП за {count}x{baseVp}");
            }
        }

        int energyCount = _dice.Count(d => d.Face == "ENERGY");
        if (energyCount > 0)
        {
            active.Energy += energyCount;
            events.Add($"+{energyCount} энергии");
        }

        int healCount = _dice.Count(d => d.Face == "HEAL");
        if (healCount > 0)
        {
            if (!active.IsInTokyo)
            {
                int before = active.Health;
                active.Health = Math.Min(10, active.Health + healCount);
                int healed = active.Health - before;
                if (healed > 0)
                    events.Add($"+{healed} HP");
            }
            else
            {
                events.Add("лечение в Токио недоступно");
            }
        }

        int attackCount = _dice.Count(d => d.Face == "ATTACK");
        if (attackCount > 0)
        {
            int bonusAttack = active.OwnedCards
                .Where(c => c.EffectType == "ATTACK_BOOST")
                .Sum(c => c.EffectValue);
            int totalDamage = attackCount + bonusAttack;

            var targets = _players.Where(p => p.IsAlive && p.Id != active.Id && p.IsInTokyo != active.IsInTokyo)
                .ToList();
            foreach (var target in targets)
            {
                DamagePlayerInternal(target, active, totalDamage, events);
            }
        }

        if (active.IsAlive && string.IsNullOrEmpty(_tokyoPlayerId))
        {
            SetTokyoOwnerInternal(active, events);
        }

        return events.Count > 0
            ? $"{active.Nickname} завершил ход: {string.Join(", ", events)}."
            : $"{active.Nickname} завершил ход без эффектов.";
    }

    private void DamagePlayerInternal(ServerPlayer target, ServerPlayer attacker, int damage, List<string> events)
    {
        target.Health -= damage;
        if (target.Health <= 0)
        {
            target.Health = 0;
            target.IsAlive = false;
            if (target.IsInTokyo)
            {
                target.IsInTokyo = false;
                if (_tokyoPlayerId == target.Id)
                    _tokyoPlayerId = string.Empty;
            }

            events.Add($"{target.Nickname} выбыл (-{damage} HP)");
        }
        else
        {
            if (target.IsInTokyo && !attacker.IsInTokyo)
            {
                target.IsInTokyo = false;
                SetTokyoOwnerInternal(attacker, events);
            }

            events.Add($"{target.Nickname} -{damage} HP");
        }
    }

    private void SetTokyoOwnerInternal(ServerPlayer player, List<string> events)
    {
        foreach (var p in _players)
            p.IsInTokyo = false;

        player.IsInTokyo = true;
        _tokyoPlayerId = player.Id;

        int entryVp = 1 + player.OwnedCards
            .Where(c => c.EffectType == "TOKYO_ENTRY_VP")
            .Sum(c => c.EffectValue);

        player.VictoryPoints += entryVp;
        events.Add($"{player.Nickname} входит в Токио (+{entryVp} ОП)");
    }

    private void AdvanceTurnInternal(bool applyTokyoStartBonus, string? turnSummary)
    {
        if (_players.Count == 0)
            return;

        for (int step = 1; step <= _players.Count; step++)
        {
            int nextIdx = (_currentTurnIndex + step) % _players.Count;
            if (_players[nextIdx].IsAlive)
            {
                _currentTurnIndex = nextIdx;
                _rollsLeftInTurn = 3;
                _dice.Clear();

                string extraNote = string.Empty;
                var nextPlayer = _players[_currentTurnIndex];
                if (applyTokyoStartBonus && nextPlayer.IsInTokyo)
                {
                    nextPlayer.VictoryPoints += 2;
                    extraNote = $" {nextPlayer.Nickname} начинает ход в Токио (+2 ОП).";
                }

                if (!string.IsNullOrWhiteSpace(turnSummary))
                {
                    _lastEventText = turnSummary + extraNote;
                }

                CheckWinConditionInternal();
                return;
            }
        }
    }

    private void CheckWinConditionInternal()
    {
        var vpWinner = _players.FirstOrDefault(p => p.IsAlive && p.VictoryPoints >= 20);
        if (vpWinner != null)
        {
            _phase = "FINISHED";
            _gameOver = new GameOverDto
            {
                WinnerId = vpWinner.Id,
                WinnerNickname = vpWinner.Nickname,
                WinnerEmail = vpWinner.Email,
                Reason = $"Набрал {vpWinner.VictoryPoints} очков победы (ОП)!"
            };
            _lastEventText = $"ПОБЕДА! {vpWinner.Nickname} набрал {vpWinner.VictoryPoints} ОП!";
            return;
        }

        var alive = _players.Where(p => p.IsAlive).ToList();
        if (alive.Count == 1)
        {
            var last = alive[0];
            _phase = "FINISHED";
            _gameOver = new GameOverDto
            {
                WinnerId = last.Id,
                WinnerNickname = last.Nickname,
                WinnerEmail = last.Email,
                Reason = "Остался единственным выжившим монстром!"
            };
            _lastEventText = $"ПОБЕДА! {last.Nickname} остался последним выжившим!";
        }
        else if (alive.Count == 0)
        {
            _phase = "FINISHED";
            _gameOver = new GameOverDto
            {
                Reason = "Все монстры пали!"
            };
            _lastEventText = "Все монстры выбыли — партия окончена.";
        }
    }

    private static SpecialCardDto CloneCard(SpecialCardDto c) => new()
    {
        Id = c.Id,
        Name = c.Name,
        Cost = c.Cost,
        Type = c.Type,
        EffectType = c.EffectType,
        EffectValue = c.EffectValue,
        Description = c.Description
    };

    private static List<SpecialCardDto> BuildCardPool() =>
    [
        new()
        {
            Id = "c1", Name = "Мгновенная слава", Cost = 3, Type = "DISCARD", EffectType = "VP_BOOST", EffectValue = 2,
            Description = "Сразу +2 ОП (сброс)"
        },
        new()
        {
            Id = "c2", Name = "Живая регенерация", Cost = 3, Type = "DISCARD", EffectType = "HEAL_BOOST",
            EffectValue = 3, Description = "Сразу +3 HP вне Токио (сброс)"
        },
        new()
        {
            Id = "c3", Name = "Удар монстра", Cost = 4, Type = "DISCARD", EffectType = "ATTACK_BOOST", EffectValue = 2,
            Description = "Сразу 2 урона по целям (сброс)"
        },
        new()
        {
            Id = "c4", Name = "Яростные когти", Cost = 4, Type = "KEEP", EffectType = "ATTACK_BOOST", EffectValue = 1,
            Description = "+1 к урону при атаке (остаётся)"
        },
        new()
        {
            Id = "c5", Name = "Король мегаполиса", Cost = 5, Type = "KEEP", EffectType = "TOKYO_ENTRY_VP",
            EffectValue = 1, Description = "+1 доп. ОП при входе в Токио (остаётся)"
        },
        new()
        {
            Id = "c6", Name = "Счастливый бросок", Cost = 2, Type = "DISCARD", EffectType = "VP_BOOST", EffectValue = 1,
            Description = "Сразу +1 ОП (сброс)"
        },
        new()
        {
            Id = "c7", Name = "Громовой рёв", Cost = 5, Type = "DISCARD", EffectType = "VP_BOOST", EffectValue = 3,
            Description = "Сразу +3 ОП (сброс)"
        },
        new()
        {
            Id = "c8", Name = "Регенерация энергии", Cost = 3, Type = "DISCARD", EffectType = "HEAL_BOOST",
            EffectValue = 2, Description = "Сразу +2 HP вне Токио (сброс)"
        }
    ];
}