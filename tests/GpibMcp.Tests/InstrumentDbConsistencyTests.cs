using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using GpibMcp.Instruments;
using Newtonsoft.Json.Linq;
using Xunit;

namespace GpibMcp.Tests
{
    /// <summary>
    /// Consistency guards over the bundled instrument database (data/instruments/*.json) so the
    /// problems found in issue #41 cannot regress: every file parses, no two files claim the same
    /// model/alias (no clashing definitions), and every identity block is schema-conformant.
    /// </summary>
    public class InstrumentDbConsistencyTests
    {
        // Recognised IdentitySpec keys; anything else means a non-conforming block (e.g. the old
        // 5350A query/response/example shape, which the loader silently ignored).
        private static readonly HashSet<string> IdentityKeys =
            new HashSet<string>(StringComparer.Ordinal) { "command", "matchRegex", "supported", "description", "errorQuery", "clearStatusQuery" };

        private static string DataDir()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null)
            {
                string candidate = Path.Combine(dir.FullName, "data", "instruments");
                if (Directory.Exists(candidate)) return candidate;
                dir = dir.Parent;
            }
            throw new DirectoryNotFoundException("Could not locate data/instruments from " + AppContext.BaseDirectory);
        }

        private static IEnumerable<(string File, JObject Json)> AllDefinitions()
        {
            foreach (var f in Directory.GetFiles(DataDir(), "*.json"))
                yield return (Path.GetFileName(f), JObject.Parse(File.ReadAllText(f)));
        }

        [Fact]
        public void EveryFile_ParsesToAnInstrumentDefinitionWithAModel()
        {
            foreach (var (file, json) in AllDefinitions())
            {
                var def = json.ToObject<InstrumentDefinition>();
                Assert.True(def != null && !string.IsNullOrWhiteSpace(def.Model), file + " has no model");
            }
        }

        [Fact]
        public void Supersedes_ListsEarlierValuesOfBlocksTheFileHas_NeverTheCurrentOne()
        {
            // A "supersedes" entry that named a missing block, or equalled the current one, would be a typo
            // or a no-op that hides one (#142).
            foreach (var (file, json) in AllDefinitions())
            {
                var supersedes = json["supersedes"] as JObject;
                if (supersedes == null) continue;
                foreach (var block in supersedes.Properties())
                {
                    Assert.True(json[block.Name] != null, file + ": supersedes '" + block.Name + "', which it does not define");
                    var earlier = Assert.IsType<JArray>(block.Value);
                    Assert.NotEmpty(earlier);
                    Assert.DoesNotContain(earlier, value => JToken.DeepEquals(value, json[block.Name]));
                }
            }
        }

        [Fact]
        public void UnchangedUserCopyFromAnyEarlierBuild_LoadsAsTheBundledDefinition()
        {
            // For every block a bundled file supersedes, a user copy holding any earlier value of it - seeded
            // from an older build, never edited - must load exactly as the bundled definition does.
            foreach (var (file, bundled) in AllDefinitions())
            {
                var supersedes = bundled["supersedes"] as JObject;
                if (supersedes == null) continue;

                InstrumentDefinition expected = LoadWithUserCopy(file, null);
                foreach (var block in supersedes.Properties())
                    foreach (JToken earlier in (JArray)block.Value)
                    {
                        var copy = (JObject)bundled.DeepClone();
                        copy.Remove("supersedes");
                        copy[block.Name] = earlier.DeepClone();
                        InstrumentDefinition actual = LoadWithUserCopy(file, copy);

                        Assert.True(JToken.DeepEquals(JObject.FromObject(expected), JObject.FromObject(actual)),
                            file + ": a user copy with an earlier '" + block.Name + "' did not load as the bundled one");
                    }
            }
        }

        /// <summary>Loads one bundled definition, layered under a user copy when one is given.</summary>
        private static InstrumentDefinition LoadWithUserCopy(string file, JObject userCopy)
        {
            string user = Path.Combine(Path.GetTempPath(), "gpibmcp-supersedes-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(user);
            try
            {
                if (userCopy != null) File.WriteAllText(Path.Combine(user, file), userCopy.ToString());
                var db = InstrumentDatabase.Load(new[] { DataDir(), user });
                string model = (string)JObject.Parse(File.ReadAllText(Path.Combine(DataDir(), file)))["model"];
                Assert.True(db.TryGet(model, out var def));
                return def;
            }
            finally { Directory.Delete(user, true); }
        }

        [Theory]
        [InlineData("DS1104Z")]
        [InlineData("DS1074Z")]
        [InlineData("DS1104Z-S")]
        public void ARigolDs1000zThatIsntAPlus_FindsTheDs1000zProfile_EvenFromAnOlderUserCopy(string model)
        {
            // #181: the DS1104Z's *IDN? says "DS1104Z", which had no definition, so its screen couldn't be captured
            // by name. A user copy seeded from an older build, with only the "DS1000Z" alias, must not hide it.
            JObject earlier = JObject.Parse(File.ReadAllText(Path.Combine(DataDir(), "DS1000Z.json")));
            earlier.Remove("supersedes");
            earlier["aliases"] = new JArray("DS1000Z");
            string user = Path.Combine(Path.GetTempPath(), "gpibmcp-aliases-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(user);
            try
            {
                File.WriteAllText(Path.Combine(user, "DS1000Z.json"), earlier.ToString());
                var db = InstrumentDatabase.Load(new[] { DataDir(), user });
                Assert.True(db.TryGet(model, out var def), model + " not found");
                Assert.Equal("DS1000Z", def.Model);
                Assert.Equal(":DISP:DATA?", def.Capture.DumpCommand);
            }
            finally { Directory.Delete(user, true); }
        }

        [Theory]
        [InlineData("8563E.json")]
        [InlineData("8560E.json")]
        public void UnchangedUserCopyFromAnyEarlierBuild_GetsTheFixedStatusModel(string file)
        {
            // #142: every statusModel this model has shipped is in its supersedes list, so a user copy seeded
            // from any earlier build loads the fixed one - SNGLS in prepare, not in the arm.
            JObject bundled = JObject.Parse(File.ReadAllText(Path.Combine(DataDir(), file)));
            foreach (JToken earlier in (JArray)bundled["supersedes"]["statusModel"])
            {
                string user = Path.Combine(Path.GetTempPath(), "gpibmcp-supersedes-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(user);
                try
                {
                    var copy = (JObject)bundled.DeepClone();
                    copy.Remove("supersedes");
                    copy["statusModel"] = earlier.DeepClone();
                    File.WriteAllText(Path.Combine(user, file), copy.ToString());

                    var db = InstrumentDatabase.Load(new[] { DataDir(), user });

                    Assert.True(db.TryGet((string)bundled["model"], out var def));
                    foreach (var op in def.StatusModel.Operations)
                    {
                        Assert.Equal("SNGLS;", op.Value.Prepare);
                        Assert.StartsWith("TS;", op.Value.Arm);
                    }
                }
                finally { Directory.Delete(user, true); }
            }
        }

        [Fact]
        public void AuditedUnitTokens_UseTheCanonicalUnitVocabulary()
        {
            // A token's `unit` (once audited) must be one canonical spelling everywhere, so the resolver can
            // map a human value to it (#46). Unaudited bare-string tokens (unit null) are skipped - they are
            // the migration backlog, flagged elsewhere. This guard keeps the audited entries consistent.
            var offenders = new List<string>();
            foreach (var (file, json) in AllDefinitions())
            {
                var def = json.ToObject<InstrumentDefinition>();
                foreach (var cmd in def.Commands ?? Enumerable.Empty<InstrumentCommand>())
                    foreach (var p in cmd.Parameters ?? Enumerable.Empty<CommandParameter>())
                        foreach (var t in p.Units ?? Enumerable.Empty<UnitToken>())
                        {
                            if (!t.IsAudited) continue;
                            string canon = UnitResolver.Canonical(t.Unit);
                            if (canon != t.Unit)
                                offenders.Add(file + ": " + cmd.Mnemonic + "/" + p.Name + " token '" + t.Token +
                                    "' unit '" + t.Unit + "' -> " + (canon == null ? "UNKNOWN unit" : "should be '" + canon + "'"));
                        }
            }
            Assert.True(offenders.Count == 0,
                "Audited unit tokens must use the canonical unit vocabulary (#46):\n  " + string.Join("\n  ", offenders));
        }

        [Fact]
        public void NoBareUnitString_LooksLikeAKnownUnit()
        {
            // Every unit-looking entry must be explicitly classified: tokenful {"token","unit"} when a
            // suffix goes on the wire, or tokenless {"unit"} when the box takes a bare number. A LEFTOVER
            // bare string that normalises to a canonical unit (e.g. "V", "Hz", "Vpp") is an un-recorded
            // gap - it cannot be told apart from "not yet audited". Genuine non-units (div, digits, code,
            // "dBm or W") stay bare freely because they are not canonical units. This guard blocks NEW
            // gaps once the floor has been classified (#46 Phase 0b).
            var offenders = new List<string>();
            foreach (var (file, json) in AllDefinitions())
            {
                var def = json.ToObject<InstrumentDefinition>();
                foreach (var cmd in def.Commands ?? Enumerable.Empty<InstrumentCommand>())
                    foreach (var p in cmd.Parameters ?? Enumerable.Empty<CommandParameter>())
                        foreach (var t in p.Units ?? Enumerable.Empty<UnitToken>())
                        {
                            if (t.IsAudited) continue;                       // classified (tokenful or tokenless)
                            if (UnitResolver.Canonical(t.Token) != null)     // bare string IS a known unit -> gap
                                offenders.Add(file + ": " + cmd.Mnemonic + "/" + p.Name + " bare unit '" + t.Token +
                                    "' must be classified as {\"token\",\"unit\"} or tokenless {\"unit\"}");
                        }
            }
            Assert.True(offenders.Count == 0,
                "Bare unit strings that look like known units must be explicitly classified (#46):\n  " +
                string.Join("\n  ", offenders));
        }

        [Fact]
        public void NoTwoFiles_ClaimTheSameModelOrAlias()
        {
            // Maps each lower-cased model/alias to the file(s) that claim it. Any name claimed by more
            // than one file is a clash (the 8656B-on-8657B bug, the 5352A double-claim, etc.).
            var claims = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var (file, json) in AllDefinitions())
            {
                var names = new List<string> { (string)json["model"] };
                if (json["aliases"] is JArray aliases)
                    names.AddRange(aliases.Select(a => (string)a));
                foreach (var n in names.Where(n => !string.IsNullOrWhiteSpace(n)))
                {
                    if (!claims.TryGetValue(n, out var files)) claims[n] = files = new List<string>();
                    if (!files.Contains(file)) files.Add(file);
                }
            }

            var clashes = claims.Where(kv => kv.Value.Count > 1)
                                .Select(kv => kv.Key + " -> " + string.Join(", ", kv.Value))
                                .ToList();
            Assert.True(clashes.Count == 0, "Clashing model/alias claims:\n  " + string.Join("\n  ", clashes));
        }

        [Fact]
        public void EveryIdentityBlock_IsSchemaConformant()
        {
            var problems = new List<string>();
            foreach (var (file, json) in AllDefinitions())
            {
                if (!(json["identity"] is JObject identity)) continue; // null/absent identity is allowed

                var unknown = identity.Properties().Select(p => p.Name).Where(k => !IdentityKeys.Contains(k)).ToList();
                if (unknown.Count > 0)
                    problems.Add(file + ": unknown identity keys [" + string.Join(", ", unknown) + "]");

                bool unsupported = identity["supported"]?.Type == JTokenType.Boolean &&
                                   !identity["supported"].Value<bool>();
                bool hasCommand = !string.IsNullOrEmpty((string)identity["command"]);
                if (!unsupported && !hasCommand)
                    problems.Add(file + ": identity must set supported=false or provide a command");
            }
            Assert.True(problems.Count == 0, "Non-conformant identity blocks:\n  " + string.Join("\n  ", problems));
        }
    }
}
