// Portado do AdvancedSteelMCP (https://github.com/Shame625/AdvancedSteelMCP), licença MIT. Ver THIRD-PARTY-NOTICES.md.
#nullable disable
using System;
using System.Collections.Generic;
using System.Data;
using System.Data.SqlClient;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Autodesk.AdvanceSteel.Modelling;

namespace Pasb.Diagnostics.AdvanceSteel.Edicao
{
    /// <summary>
    /// Read-only access to the Advance Steel SQL LocalDB databases (AstorProfiles, AstorBase, ...),
    /// where profiles, materials, bolt sets and other catalogue data live.
    /// </summary>
    internal static class DatabaseHandlers
    {
        private static string _instance;

        private sealed record DbInfo(string Name, string File);

        /// <summary>LocalDB instance from the Advance Steel DatabaseConfiguration.xml of the running version.</summary>
        internal static string Instance => _instance ??= FindInstance();

        private static string FindInstance()
        {
            string year = Regex.Match(Environment.ProcessPath ?? "", @"20\d\d").Value;
            string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Autodesk");
            try
            {
                foreach (string dir in Directory.GetDirectories(root, "Advance Steel " + (year.Length > 0 ? year : "*")))
                    foreach (string country in Directory.GetDirectories(dir))
                    {
                        string config = Path.Combine(country, "Configuration", "DatabaseConfiguration.xml");
                        if (!File.Exists(config)) continue;
                        Match m = Regex.Match(File.ReadAllText(config), @"Server=(\(LocalDB\)\\[^;""]+)", RegexOptions.IgnoreCase);
                        if (m.Success) return m.Groups[1].Value;
                    }
            }
            catch (Exception) { }
            return @"(LocalDB)\AdvanceSteel" + (year.Length > 0 ? year : "2027");
        }

        private static SqlConnection Open(string database)
        {
            var builder = new SqlConnectionStringBuilder
            {
                DataSource = Instance,
                IntegratedSecurity = true,
                InitialCatalog = database,
                ConnectTimeout = 20,
            };
            var connection = new SqlConnection(builder.ConnectionString);
            connection.Open();
            return connection;
        }

        private static List<DbInfo> AttachedDatabases()
        {
            var list = new List<DbInfo>();
            using SqlConnection connection = Open("master");
            using var command = new SqlCommand(
                "SELECT d.name, mf.physical_name FROM sys.databases d " +
                "JOIN sys.master_files mf ON mf.database_id = d.database_id AND mf.type = 0 " +
                "WHERE d.database_id > 4 AND d.state = 0", connection);
            using SqlDataReader reader = command.ExecuteReader();
            while (reader.Read()) list.Add(new DbInfo(reader.GetString(0), reader.GetString(1)));
            return list;
        }

        /// <summary>Maps a friendly name such as "AstorProfiles" to the attached database name.</summary>
        private static string ResolveDatabase(string friendly)
        {
            List<DbInfo> attached = AttachedDatabases();
            List<DbInfo> hits = attached.Where(d =>
                string.Equals(Path.GetFileNameWithoutExtension(d.File), friendly, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(d.Name, friendly, StringComparison.OrdinalIgnoreCase)).ToList();
            if (hits.Count == 0)
                throw new McpException($"Database '{friendly}' is not attached. Available: " +
                                       string.Join(", ", attached.Select(d => Path.GetFileNameWithoutExtension(d.File)).Distinct()));
            // Several country folders may be attached; the one in use is written to most recently.
            return hits.OrderByDescending(h => SafeLastWrite(h.File)).First().Name;
        }

        private static DateTime SafeLastWrite(string file)
        {
            try { return File.GetLastWriteTimeUtc(Path.ChangeExtension(file, null) + "_log.ldf"); }
            catch (Exception) { return DateTime.MinValue; }
        }

        public static JsonNode ListDatabases(Params p) =>
            new JsonObject
            {
                ["instance"] = Instance,
                ["databases"] = Json.Array(AttachedDatabases().OrderBy(d => d.File).Select(d => (JsonNode)new JsonObject
                {
                    ["name"] = Path.GetFileNameWithoutExtension(d.File),
                    ["file"] = d.File,
                })),
                ["hint"] = "Query with db_query, e.g. SELECT TABLE_NAME FROM INFORMATION_SCHEMA.TABLES ORDER BY 1",
            };

        private static readonly Regex Forbidden = new(
            @"\b(insert|update|delete|merge|drop|alter|create|truncate|exec|execute|grant|revoke|deny|backup|restore|dbcc|shutdown|kill|reconfigure|attach|detach|into|openrowset|opendatasource|bulk)\b|\bsp_|\bxp_",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public static JsonNode Query(Params p)
        {
            string sql = p.RequireStr("sql").Trim().TrimEnd(';');
            if (!Regex.IsMatch(sql, @"^(select|with)\b", RegexOptions.IgnoreCase) || Forbidden.IsMatch(sql) || sql.Contains(';'))
                throw new McpException("Only a single read-only SELECT (or WITH ... SELECT) statement is allowed.");
            int maxRows = Math.Clamp(p.Int("max_rows", 200), 1, 5000);
            (JsonArray columns, JsonArray rows, bool truncated) = Run(p.Str("database") ?? "AstorProfiles", sql, maxRows);
            return new JsonObject { ["columns"] = columns, ["rows"] = rows, ["row_count"] = rows.Count, ["truncated"] = truncated };
        }

        private static (JsonArray columns, JsonArray rows, bool truncated) Run(string database, string sql, int maxRows,
                                                                             IDictionary<string, object> parameters = null)
        {
            using SqlConnection connection = Open(ResolveDatabase(database));
            using SqlTransaction transaction = connection.BeginTransaction(IsolationLevel.ReadUncommitted);
            using var command = new SqlCommand(sql, connection, transaction) { CommandTimeout = 60 };
            if (parameters != null)
                foreach (KeyValuePair<string, object> kv in parameters) command.Parameters.AddWithValue(kv.Key, kv.Value ?? DBNull.Value);

            var columns = new JsonArray();
            var rows = new JsonArray();
            bool truncated = false;
            using (SqlDataReader reader = command.ExecuteReader())
            {
                for (int i = 0; i < reader.FieldCount; i++) columns.Add(reader.GetName(i));
                while (reader.Read())
                {
                    if (rows.Count >= maxRows) { truncated = true; break; }
                    var row = new JsonArray();
                    for (int i = 0; i < reader.FieldCount; i++) row.Add(Cell(reader.IsDBNull(i) ? null : reader.GetValue(i)));
                    rows.Add(row);
                }
            }
            transaction.Rollback();
            return (columns, rows, truncated);
        }

        private static JsonNode Cell(object v) => v switch
        {
            null => null,
            string s => s,
            bool b => b,
            byte or short or int or long => Convert.ToInt64(v),
            float or double or decimal => Geo.R(Convert.ToDouble(v), 6),
            DateTime d => d.ToString("s"),
            byte[] bytes => $"<{bytes.Length} bytes>",
            _ => v.ToString(),
        };

        // ---------------------------------------------------------------- AstorBase look-ups (roles, materials, coatings)

        private static readonly Dictionary<string, List<(string Key, string Name)>> Lookups = new(StringComparer.OrdinalIgnoreCase);

        private static List<(string Key, string Name)> Lookup(string table)
        {
            if (Lookups.TryGetValue(table, out List<(string, string)> cached)) return cached;
            JsonArray rows;
            try { (_, rows, _) = Run("AstorBase", $"SELECT [Key], RunName FROM [{table}]", int.MaxValue); }
            catch (SqlException) { (_, rows, _) = Run("AstorBase", $"SELECT [Key], [Key] FROM [{table}]", int.MaxValue); }
            List<(string, string)> list = rows.Where(r => r[0] != null).Select(r => ((string)r[0], (string)r[1])).ToList();
            Lookups[table] = list;
            return list;
        }

        /// <summary>
        /// Maps a user value to the catalogue key Advance Steel expects (key or display name, case-insensitive).
        /// Advance Steel silently ignores unknown keys, so unknown values are reported with suggestions.
        /// </summary>
        internal static string ResolveKey(string table, string what, string value)
        {
            string v = value?.Trim();
            if (string.IsNullOrEmpty(v)) return v;
            List<(string Key, string Name)> list;
            try { list = Lookup(table); }
            catch (Exception) { return v; } // catalogue unavailable: let Advance Steel decide
            foreach ((string Key, string Name) e in list)
                if (string.Equals(e.Key, v, StringComparison.OrdinalIgnoreCase)) return e.Key;
            foreach ((string Key, string Name) e in list)
                if (string.Equals(e.Name, v, StringComparison.OrdinalIgnoreCase)) return e.Key;
            IEnumerable<string> similar = list
                .Where(e => e.Key.Contains(v, StringComparison.OrdinalIgnoreCase) || (e.Name ?? "").Contains(v, StringComparison.OrdinalIgnoreCase))
                .Take(20).Select(e => e.Name == null || e.Name == e.Key ? e.Key : $"{e.Key} ({e.Name})");
            string hint = string.Join(", ", similar);
            throw new McpException($"Unknown {what} '{value}'. " +
                                   (hint.Length > 0 ? "Did you mean: " + hint + "?" : $"Valid values are in AstorBase table {table} (pasb_db_query)."));
        }

        // ---------------------------------------------------------------- profiles

        /// <summary>A section table of the profile catalogue (ProfileMasterTable row whose table has SectionName).</summary>
        private sealed record SectionTable(string Type, string Table, string RunName, bool HasStandardName, string H, string B, string G);

        internal sealed record ProfileHit(string Type, string Name, string Standard, string Table, double? H, double? B, double? KgPerM)
        {
            public string Full => Type + Objects.ProfileSeparator + Name;
        }

        private static List<SectionTable> _sectionTables;

        private static List<SectionTable> SectionTables()
        {
            if (_sectionTables != null) return _sectionTables;
            var columns = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            (_, JsonArray columnRows, _) = Run("AstorProfiles", "SELECT TABLE_NAME, COLUMN_NAME FROM INFORMATION_SCHEMA.COLUMNS", int.MaxValue);
            foreach (JsonNode row in columnRows)
            {
                string table = (string)row[0];
                if (!columns.TryGetValue(table, out List<string> list)) columns[table] = list = new List<string>();
                list.Add((string)row[1]);
            }

            var tables = new List<SectionTable>();
            (_, JsonArray masterRows, _) = Run("AstorProfiles", "SELECT TypeNameText, TableName, RunName FROM ProfileMasterTable", int.MaxValue);
            foreach (JsonNode row in masterRows)
            {
                string type = (string)row[0], table = (string)row[1], run = (string)row[2];
                // zzz*/z_2019_* tables are obsolete copies kept by Advance Steel for old models.
                if (string.IsNullOrEmpty(type) || string.IsNullOrEmpty(table) || table.StartsWith("z", StringComparison.OrdinalIgnoreCase)) continue;
                if (!columns.TryGetValue(table, out List<string> cols) || !cols.Contains("SectionName", StringComparer.OrdinalIgnoreCase)) continue;
                string Column(string prefix) => cols.FirstOrDefault(c => c.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
                tables.Add(new SectionTable(type, table, run, cols.Contains("StandardName", StringComparer.OrdinalIgnoreCase),
                                            Column("h ("), Column("b ("), Column("G (")));
            }
            return _sectionTables = tables;
        }

        private static string Normalize(string s) => new string(s.Where(c => !char.IsWhiteSpace(c)).ToArray()).ToUpperInvariant();

        /// <summary>Catalogue sections matching the query (all space-separated tokens must occur; exact = whole name).</summary>
        internal static List<ProfileHit> FindProfiles(string query, string typeFilter, bool exact, int max)
        {
            string[] tokens = query.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries).Select(Normalize).ToArray();
            if (tokens.Length == 0) throw new McpException("Empty profile query.");
            string whole = Normalize(query);

            string Esc(string s) => s.Replace("'", "''");
            string Num(string column) => column == null ? "CAST(NULL AS float)" : $"TRY_CAST([{column.Replace("]", "]]")}] AS float)";
            string Matches(string column) => exact
                ? $"UPPER(REPLACE({column},' ','')) = @q"
                : string.Join(" AND ", tokens.Select((_, i) => $"UPPER(REPLACE({column},' ','')) LIKE @t{i}"));

            var parameters = new Dictionary<string, object> { ["@q"] = whole };
            for (int i = 0; i < tokens.Length; i++) parameters[$"@t{i}"] = "%" + tokens[i].Replace("[", "[[]").Replace("%", "[%]").Replace("_", "[_]") + "%";

            List<SectionTable> tables = SectionTables()
                .Where(t => string.IsNullOrWhiteSpace(typeFilter) ||
                            t.Type.IndexOf(typeFilter, StringComparison.OrdinalIgnoreCase) >= 0 ||
                            (t.RunName ?? "").IndexOf(typeFilter, StringComparison.OrdinalIgnoreCase) >= 0)
                .ToList();

            var hits = new List<ProfileHit>();
            foreach (SectionTable[] chunk in tables.Chunk(60))
            {
                IEnumerable<string> parts = chunk.Select(t =>
                {
                    string where = Matches("CAST(SectionName AS nvarchar(200))");
                    if (t.HasStandardName) where = $"({where}) OR ({Matches("CAST(StandardName AS nvarchar(200))")})";
                    return $"SELECT N'{Esc(t.Type)}' AS T, N'{Esc(t.Table)}' AS TB, CAST(SectionName AS nvarchar(200)) AS S, " +
                           $"{(t.HasStandardName ? "CAST(StandardName AS nvarchar(200))" : "CAST(NULL AS nvarchar(200))")} AS SN, " +
                           $"{Num(t.H)} AS H, {Num(t.B)} AS B, {Num(t.G)} AS G FROM [{t.Table.Replace("]", "]]")}] WHERE {where}";
                });
                (_, JsonArray rows, _) = Run("AstorProfiles", string.Join(" UNION ALL ", parts), 2000, parameters);
                foreach (JsonNode r in rows)
                {
                    if (r[2] == null) continue;
                    hits.Add(new ProfileHit((string)r[0], (string)r[2], (string)r[3], (string)r[1],
                                            r[4]?.GetValue<double>(), r[5]?.GetValue<double>(), r[6]?.GetValue<double>()));
                }
            }

            return hits.GroupBy(h => h.Full).Select(g => g.First())
                .OrderByDescending(h => Score(h, whole)).ThenBy(h => h.Type).ThenBy(h => h.Name, StringComparer.OrdinalIgnoreCase)
                .Take(max).ToList();
        }

        /// <summary>Ranking: exact name first, then the European DIN/EN tables Advance Steel uses by default.</summary>
        private static double Score(ProfileHit h, string whole)
        {
            double score = 0;
            if (Normalize(h.Name) == whole || Normalize(h.Standard ?? "") == whole) score += 100;
            if (h.Type.Contains("DIN18800-1", StringComparison.OrdinalIgnoreCase)) score += 10;
            else if (h.Type.Contains("EN 10", StringComparison.OrdinalIgnoreCase) || h.Type.Contains("EN10", StringComparison.OrdinalIgnoreCase)) score += 8;
            else if (h.Type.Contains("DIN", StringComparison.OrdinalIgnoreCase) || h.Table == "EXT_Flat") score += 5;
            if (h.Table.Contains("half", StringComparison.OrdinalIgnoreCase)) score -= 20;
            return score - h.Name.Length * 0.01;
        }

        public static JsonNode SearchProfiles(Params p)
        {
            int limit = Math.Clamp(p.Int("limit", 50), 1, 500);
            List<ProfileHit> hits = FindProfiles(p.RequireStr("query"), p.Str("section_type"), exact: false, limit);
            return new JsonObject
            {
                ["count"] = hits.Count,
                ["profiles"] = Json.Array(hits.Select(h => (JsonNode)new JsonObject
                {
                    ["profile"] = h.Full,
                    ["section_type"] = h.Type,
                    ["name"] = h.Name,
                    ["h_mm"] = h.H, ["b_mm"] = h.B, ["kg_per_m"] = h.KgPerM,
                })),
                ["hint"] = hits.Count == 0 ? "No match. Try fewer characters (e.g. \"HEA\"), or check section types with db_query on ProfileMasterTable." : null,
            };
        }
    }

    internal static class Profiles
    {
        public static (string type, string name) Split(string full)
        {
            int i = full.IndexOf(Objects.ProfileMarker, StringComparison.Ordinal);
            if (i < 0) throw new McpException($"'{full}' is not a full profile name (SectionType{Objects.ProfileSeparator}SectionName).");
            return (full[..i], full[(i + Objects.ProfileMarker.Length)..].TrimStart('#'));
        }

        /// <summary>
        /// Accepts the full internal name ("HEA  DIN18800-1#@§@#HEA200"), "SectionType|SectionName",
        /// or a bare section name ("HEA200", "IPE 300") looked up in the model first and then in the catalogue.
        /// </summary>
        public static string Resolve(string profile, string sectionType)
        {
            profile = profile.Trim();
            if (profile.Contains(Objects.ProfileMarker))
            {
                var (type, name) = Split(profile);
                return type + Objects.ProfileSeparator + name;
            }
            int bar = profile.IndexOf('|');
            if (bar > 0) return profile[..bar].Trim() + Objects.ProfileSeparator + profile[(bar + 1)..].Trim();

            if (string.IsNullOrWhiteSpace(sectionType))
            {
                string compact = Compact(profile);
                foreach (Beam b in Objects.All(new[] { "beam" }).OfType<Beam>())
                {
                    try
                    {
                        if (string.Equals(Compact(b.ProfSectionName), compact, StringComparison.OrdinalIgnoreCase))
                            return Objects.FullProfileName(b);
                    }
                    catch (Exception) { }
                }
            }

            List<DatabaseHandlers.ProfileHit> hits = DatabaseHandlers.FindProfiles(profile, sectionType, exact: true, max: 5);
            if (hits.Count > 0) return hits[0].Full;

            List<DatabaseHandlers.ProfileHit> similar = DatabaseHandlers.FindProfiles(profile, sectionType, exact: false, max: 8);
            throw new McpException($"Unknown profile '{profile}'" + (sectionType != null ? $" in section type '{sectionType}'" : "") + ". " +
                                   (similar.Count > 0 ? "Similar: " + string.Join("; ", similar.Select(h => $"{h.Name} ({h.Type})")) + "." : "") +
                                   " Use pasb_search_profiles.");
        }

        private static string Compact(string s) => new string(s.Where(c => !char.IsWhiteSpace(c)).ToArray());
    }
}
