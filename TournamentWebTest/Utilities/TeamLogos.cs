using TournamentLibrary.Teams;

namespace TournamentWebTest.Utilities
{
    /// <summary>
    /// Cache für die Logo-Data-URIs der Teams (Base64LogoBig ist 100-350 KB groß,
    /// daher wird der String nur einmal pro Team zusammengesetzt).
    /// </summary>
    public static class TeamLogos
    {
        public const string Placeholder = "images/placeholder.png";

        private static readonly Dictionary<Team, string> _cache = new(ReferenceEqualityComparer.Instance);

        public static string GetSrc(Team? team)
        {
            if (team == null)
                return Placeholder;

            if (_cache.TryGetValue(team, out var src))
                return src;

            src = string.IsNullOrWhiteSpace(team.Base64LogoBig)
                ? Placeholder
                : $"data:image/png;base64,{team.Base64LogoBig}";

            _cache[team] = src;
            return src;
        }
    }
}
