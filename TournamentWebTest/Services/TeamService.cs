using Microsoft.AspNetCore.Components;
using System.Net.Http.Json;
using TournamentLibrary.Teams;

namespace TournamentWebTest.Services
{
    /// <summary>
    /// Lädt die Teams aus wwwroot/Data/Teams genau einmal pro App-Sitzung.
    /// Der Ladevorgang ist statisch, damit alle Instanzen (auch per "new" erzeugte) denselben Task teilen.
    /// </summary>
    public class TeamService
    {
        private const string TeamsFolder = "Data/Teams";
        private const int MaxParallelDownloads = 6;

        private readonly HttpClient _http;
        private readonly NavigationManager _navigationManager;

        private static readonly object _lock = new();
        private static Task<List<Team>>? _loadTask;

        #region Status

        /// <summary>Alle Teams geladen</summary>
        public static bool IsLoaded { get; private set; }

        /// <summary>Ladevorgang läuft</summary>
        public static bool IsLoading { get; private set; }

        /// <summary>Anzahl bereits geladener Dateien</summary>
        public static int LoadedCount => _loadedCount;
        private static int _loadedCount;

        /// <summary>Anzahl Dateien laut index.json</summary>
        public static int TotalCount { get; private set; }

        /// <summary>Fehlertext, falls die Teamliste nicht geladen werden konnte</summary>
        public static string? LoadError { get; private set; }

        /// <summary>Fortschritt 0..100</summary>
        public static int ProgressPercent => TotalCount == 0 ? 0 : (int)Math.Round(LoadedCount * 100.0 / TotalCount);

        /// <summary>Wird bei jeder Fortschrittsänderung ausgelöst</summary>
        public static event Action? LoadStateChanged;

        public static List<Team> Teams { get; private set; } = new();

        #endregion

        public TeamService(HttpClient http, NavigationManager navigationManager)
        {
            _http = http;
            _navigationManager = navigationManager;
        }

        /// <summary>
        /// Startet den Ladevorgang (falls noch nicht gestartet) und liefert immer denselben Task.
        /// </summary>
        public Task<List<Team>> EnsureLoadedAsync()
        {
            lock (_lock)
            {
                // Nach einem Fehler erneut versuchen dürfen
                if (_loadTask == null || (_loadTask.IsCompleted && !IsLoaded))
                {
                    _loadTask = LoadInternalAsync();
                }
                return _loadTask;
            }
        }

        /// <summary>
        /// Kompatibilität zu bestehendem Code
        /// </summary>
        public Task<List<Team>> LoadTeamsAsync() => EnsureLoadedAsync();

        private async Task<List<Team>> LoadInternalAsync()
        {
            IsLoading = true;
            LoadError = null;
            Interlocked.Exchange(ref _loadedCount, 0);
            TotalCount = 0;
            Notify();

            try
            {
                // WICHTIG: kein führender Slash, damit es auch unter /TournamentWebTest/ (GitHub Pages) funktioniert
                var filenames = await _http.GetFromJsonAsync<List<string>>($"{TeamsFolder}/index.json");
                if (filenames == null || filenames.Count == 0)
                {
                    LoadError = "index.json enthält keine Teams.";
                    return Teams;
                }

                TotalCount = filenames.Count;
                Notify();

                var results = new Team?[filenames.Count];
                using var throttler = new SemaphoreSlim(MaxParallelDownloads);

                var tasks = filenames.Select(async (file, index) =>
                {
                    await throttler.WaitAsync();
                    try
                    {
                        results[index] = await LoadTeamFileAsync(file);
                    }
                    finally
                    {
                        throttler.Release();
                        Interlocked.Increment(ref _loadedCount);
                        Notify();
                    }
                });

                await Task.WhenAll(tasks);

                var loaded = results.Where(t => t != null).Cast<Team>().ToList();
                Teams.Clear();
                Teams.AddRange(loaded);
                IsLoaded = true;
                Console.WriteLine($"Teams geladen: {loaded.Count}/{filenames.Count}");
            }
            catch (Exception ex)
            {
                LoadError = $"Fehler beim Laden der Teamliste: {ex.Message}";
                Console.WriteLine(LoadError);
            }
            finally
            {
                IsLoading = false;
                Notify();
            }

            return Teams;
        }

        private async Task<Team?> LoadTeamFileAsync(string file)
        {
            try
            {
                var json = await _http.GetStringAsync($"{TeamsFolder}/{Uri.EscapeDataString(file)}");
                var teamFile = TournamentLibrary.Utilities.JsonConverter.Deserialize<TournamentLibrary.Teams.File>(json);
                var team = teamFile?.GetTeam(file);
                if (team != null)
                {
                    team.Base64LogoBig = teamFile!.Base64LogoBig;
                }
                return team;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Fehler beim Laden von {file}: {ex.Message}");
                return null;
            }
        }

        private static void Notify() => LoadStateChanged?.Invoke();
    }
}
