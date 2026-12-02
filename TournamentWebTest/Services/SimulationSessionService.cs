using TournamentLibrary;
using TournamentLibrary.Matches;
using TournamentLibrary.Teams;
using TournamentLibrary.Types;
using TournamentLibrary.Utilities;
using TournamentWebTest.Model;
using TournamentWebTest.Utilities;

namespace TournamentWebTest.Services
{
    /// <summary>
    /// Hält den kompletten UI-Kontext der Simulation (Spielpläne, Tabellen, Farben, Timer, Tabs, Log).
    /// Da Scoped-Services in Blazor WASM pro App-Sitzung leben, bleibt der Zustand beim Seitenwechsel erhalten.
    /// Alle Turnier-Aktionen laufen weiterhin über den <see cref="SimulationService"/>.
    /// </summary>
    public class SimulationSessionService : IDisposable
    {
        private const int MaxLogEntries = 40;

        private readonly SimulationService _simulation;
        private Tournament? _boundTournament;
        private bool _suppressServiceEvents;

        #region Events

        /// <summary>Daten (Spielpläne, Tabellen, aktuelles Spiel) haben sich geändert</summary>
        public event Action? Changed;

        /// <summary>Spielzeit des aktuellen Spiels hat sich geändert</summary>
        public event Action? TimeChanged;

        #endregion

        #region UI-Kontext

        public static readonly TournamentMode[] AvailableModes =
        {
            TournamentMode.Bwk2026,
            TournamentMode.HartmutLayerCup2026,
            TournamentMode.AllianzCup2027,
        };

        public TournamentMode SelectedMode { get; set; } = AvailableModes[0];
        public string ActiveTab { get; set; } = "live";
        public string ScheduleFilter { get; set; } = "all";
        public int ResultInputA { get; set; }
        public int ResultInputB { get; set; }

        #endregion

        #region Anzeigedaten

        public Tournament? Tournament => _simulation.Tournament;
        public Match? CurrentMatch => Tournament?.CurrentMatch;

        public Dictionary<Team, string> TeamColors { get; } = new();
        public List<WebGroup> TablesStage1 { get; } = new();
        public List<WebGroup> TablesStage2 { get; } = new();
        public List<FinalTableItem> FinalTable { get; } = new();
        public WebSchedule ScheduleFull { get; } = new();
        public WebSchedule ScheduleStage1 { get; } = new();
        public WebSchedule ScheduleStage2 { get; } = new();
        public WebSchedule SchedulePlayoffs { get; } = new();

        /// <summary>
        /// Gruppentabelle des aktuellen Spiels (null bei Playoff-/Showspielen)
        /// </summary>
        public WebGroup? CurrentGroupTable
        {
            get
            {
                var match = CurrentMatch;
                if (match == null || !match.HasGroup)
                    return null;
                return TablesStage1.Concat(TablesStage2).FirstOrDefault(g => g.Group == match.Group);
            }
        }

        public TimeSpan CurrentTime { get; private set; } = TimeSpan.Zero;
        public List<SimulationLogEntry> Log { get; } = new();

        public int MatchesTotal => ScheduleFull.MatchEntries.Count;
        public int MatchesFinished => ScheduleFull.MatchEntries.Count(m => m.IsFinished);
        public int ProgressPercent => MatchesTotal == 0 ? 0 : (int)Math.Round(MatchesFinished * 100.0 / MatchesTotal);

        #endregion

        #region Freigaben

        public bool HasTournament => Tournament != null;

        public bool HasGroupStage2 => Tournament != null && Tournament.Mode.HasGroupStage2();

        public bool CanSimulateStage1 =>
            Tournament != null &&
            !Tournament.GroupStage2.HasStarted &&
            !Tournament.HavePlayoffsStarted &&
            !Tournament.GroupStage1.IsFinished;

        public bool CanSimulateStage2 =>
            HasGroupStage2 &&
            Tournament!.GroupStage1.IsFinished &&
            !Tournament.HavePlayoffsStarted &&
            !Tournament.GroupStage2.IsFinished;

        public bool CanSimulatePlayoffs =>
            Tournament != null &&
            (HasGroupStage2 ? Tournament.GroupStage2.IsFinished : Tournament.GroupStage1.IsFinished) &&
            Tournament.FinalStage.GetFixtures().Any(m => !m.IsFinished);

        public bool IsTournamentFinished => Tournament != null && MatchesTotal > 0 && MatchesFinished == MatchesTotal;

        public bool IsCurrentMatchRunning => CurrentMatch != null && CurrentMatch.IsLive && Tournament?.CurrentTimerState == TournamentLibrary.Timers.State.Running;

        #endregion

        public SimulationSessionService(SimulationService simulation)
        {
            _simulation = simulation;
            _simulation.StateChanged += OnSimulationStateChanged;
            if (_simulation.Tournament != null)
            {
                Bind(_simulation.Tournament);
                Refresh();
            }
        }

        #region Aktionen

        /// <summary>
        /// Neues Turnier aus dem gewählten Modus erstellen
        /// </summary>
        public bool CreateTournament()
        {
            if (!TeamService.IsLoaded)
            {
                AddLog("Teams sind noch nicht geladen.", "warning");
                Changed?.Invoke();
                return false;
            }

            var before = Tournament;
            Execute(() => _simulation.CreateTournament(SelectedMode), null);

            if (Tournament == null || Tournament == before)
            {
                AddLog($"Turnier ({SelectedMode}) konnte nicht erstellt werden.", "danger");
                Changed?.Invoke();
                return false;
            }

            Log.Clear();
            AddLog($"Turnier „{Tournament.Name}“ erstellt ({Tournament.Teams.Count} Teams).", "success");
            Changed?.Invoke();
            return true;
        }

        /// <summary>
        /// Geladenes Turnier übernehmen
        /// </summary>
        public bool SetTournament(Tournament? tournament, string source)
        {
            if (tournament == null)
                return false;

            Execute(() => _simulation.SetNewTournament(tournament), null);
            Log.Clear();
            AddLog($"Turnier „{tournament.Name}“ geladen ({source}).", "success");
            Changed?.Invoke();
            return true;
        }

        public void NextMatch() => Execute(() => _simulation.SetNextMatch(), "Nächstes Spiel gesetzt");
        public void StartMatch() => Execute(_simulation.StartMatch, "Spiel gestartet");
        public void PauseMatch() => Execute(_simulation.PauseMatch, "Spiel pausiert");
        public void ContinueMatch() => Execute(_simulation.ContinueMatch, "Spiel fortgesetzt");
        public void StopMatch() => Execute(_simulation.StopMatch, "Spiel gestoppt");
        public void AddGoal(bool teamA) => Execute(() => _simulation.AddGoal(teamA), $"Tor {TeamName(teamA)}", "success");
        public void RemoveGoal(bool teamA) => Execute(() => _simulation.RemoveGoal(teamA), $"Tor zurückgenommen ({TeamName(teamA)})", "secondary");
        public void AddTimePenalty(bool teamA) => Execute(() => _simulation.AddTimePenalty(teamA), $"Zeitstrafe {TeamName(teamA)}", "warning");
        public void RemoveTimePenalty(bool teamA) => Execute(() => _simulation.RemoveLastTimePenalty(teamA), $"Zeitstrafe entfernt ({TeamName(teamA)})", "secondary");
        public void SetMatchTo5s() => Execute(_simulation.SetMatchTo5s, "Restzeit auf 5 s gesetzt");
        public void SimulateCurrentMatch() => Execute(_simulation.SimulateCurrentMatch, "Aktuelles Spiel simuliert", "info");
        public void SimulateStage1() => Execute(_simulation.SimulateStage1, "Stage 1 simuliert", "info");
        public void SimulateStage2() => Execute(_simulation.SimulateStage2, "Stage 2 simuliert", "info");
        public void SimulatePlayoffs() => Execute(_simulation.SimulatePlayoffs, "Playoffs simuliert", "info");

        public void ApplyResult()
        {
            var a = Math.Max(0, ResultInputA);
            var b = Math.Max(0, ResultInputB);
            Execute(() => _simulation.SetResult(a, b), $"Ergebnis gesetzt: {a}:{b}", "info");
        }

        /// <summary>
        /// Alle verbleibenden Phasen nacheinander simulieren
        /// </summary>
        public void SimulateToEnd()
        {
            if (Tournament == null)
                return;

            Execute(() =>
            {
                if (CanSimulateStage1)
                {
                    _simulation.SimulateStage1();
                    Tournament.ForceModeHandlerTournamentProgress();
                }
                if (CanSimulateStage2)
                {
                    _simulation.SimulateStage2();
                    Tournament.ForceModeHandlerTournamentProgress();
                }
                // Playoff-Runden bauen aufeinander auf -> mehrfach durchlaufen
                for (int i = 0; i < 10 && CanSimulatePlayoffs; i++)
                {
                    _simulation.SimulatePlayoffs();
                    Tournament.ForceModeHandlerTournamentProgress();
                }
            }, "Turnier bis zum Ende simuliert", "info");
        }

        public void ClearLog()
        {
            Log.Clear();
            Changed?.Invoke();
        }

        #endregion

        #region Intern

        /// <summary>
        /// Aktion ausführen, danach einmalig aktualisieren
        /// </summary>
        private void Execute(Action action, string? logText, string level = "primary")
        {
            _suppressServiceEvents = true;
            try
            {
                action();
            }
            catch (Exception ex)
            {
                AddLog($"Fehler: {ex.Message}", "danger");
                Console.WriteLine(ex);
            }
            finally
            {
                _suppressServiceEvents = false;
            }

            EnsureBound();
            Refresh();

            if (logText != null)
                AddLog(logText, level);

            Changed?.Invoke();
        }

        private void OnSimulationStateChanged()
        {
            if (_suppressServiceEvents)
                return;

            EnsureBound();
            Refresh();
            Changed?.Invoke();
        }

        private void EnsureBound()
        {
            if (Tournament != _boundTournament)
                Bind(Tournament);
        }

        /// <summary>
        /// Turnier anbinden und alle Listen neu aufbauen
        /// </summary>
        private void Bind(Tournament? tournament)
        {
            if (_boundTournament != null)
            {
                _boundTournament.MatchTimer_Tick -= Tournament_MatchTimer_Tick;
            }

            _boundTournament = tournament;

            TeamColors.Clear();
            TablesStage1.Clear();
            TablesStage2.Clear();
            FinalTable.Clear();
            ScheduleFull.MatchEntries.Clear();
            ScheduleStage1.MatchEntries.Clear();
            ScheduleStage2.MatchEntries.Clear();
            SchedulePlayoffs.MatchEntries.Clear();
            CurrentTime = TimeSpan.Zero;

            if (tournament == null)
                return;

            tournament.MatchTimer_Tick += Tournament_MatchTimer_Tick;

            var teams = tournament.Teams;
            for (int i = 0; i < teams.Count; i++)
            {
                TeamColors[teams[i]] = Colors.TeamColors[i % Colors.TeamColors.Length];
            }

            foreach (var group in tournament.GroupStage1.Groups)
                TablesStage1.Add(new WebGroup(group));

            foreach (var group in tournament.GroupStage2.Groups)
                TablesStage2.Add(new WebGroup(group));

            tournament.GetScheduledMatches().RefreshScheduleList(ScheduleFull.MatchEntries, false);
            tournament.GroupStage1.Fixtures.RefreshScheduleList(ScheduleStage1.MatchEntries, false);
            tournament.GroupStage2.Fixtures.RefreshScheduleList(ScheduleStage2.MatchEntries, false);
            tournament.FinalStage.GetFixtures().RefreshScheduleList(SchedulePlayoffs.MatchEntries, false);

            CurrentTime = tournament.CurrentMatchTime;
        }

        /// <summary>
        /// Werte der Listen aktualisieren
        /// </summary>
        private void Refresh()
        {
            var tournament = Tournament;
            if (tournament == null)
                return;

            try
            {
                tournament.ForceModeHandlerTournamentProgress();

                ScheduleFull.MatchEntries.RefreshMatches();
                ScheduleStage1.MatchEntries.RefreshMatches();
                ScheduleStage2.MatchEntries.RefreshMatches();
                SchedulePlayoffs.MatchEntries.RefreshMatches();

                foreach (var item in TablesStage1)
                    item.Refresh();
                foreach (var item in TablesStage2)
                    item.Refresh();

                FinalTable.Clear();
                foreach (var item in tournament.GetFinalTable())
                {
                    FinalTable.Add(new FinalTableItem((int)item.Place, item.Team));
                }

                if (CurrentMatch == null || CurrentMatch.HasNotBeenStarted)
                {
                    CurrentTime = CurrentMatch?.Settings.Time ?? TimeSpan.Zero;
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Fehler beim Aktualisieren: {ex.Message}");
            }
        }

        private void Tournament_MatchTimer_Tick(object? sender, TimeSpan e)
        {
            CurrentTime = e;
            TimeChanged?.Invoke();
        }

        private string TeamName(bool teamA)
        {
            var match = CurrentMatch;
            if (match == null)
                return teamA ? "Team A" : "Team B";
            return teamA ? match.NameTeamA : match.NameTeamB;
        }

        private void AddLog(string text, string level)
        {
            Log.Insert(0, new SimulationLogEntry(DateTime.Now, text, level));
            if (Log.Count > MaxLogEntries)
                Log.RemoveRange(MaxLogEntries, Log.Count - MaxLogEntries);
        }

        #endregion

        public void Dispose()
        {
            _simulation.StateChanged -= OnSimulationStateChanged;
            if (_boundTournament != null)
                _boundTournament.MatchTimer_Tick -= Tournament_MatchTimer_Tick;
        }
    }

    /// <summary>
    /// Eintrag im Ereignisprotokoll der Simulation
    /// </summary>
    public record SimulationLogEntry(DateTime Timestamp, string Text, string Level);
}
