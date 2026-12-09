// The launcher's languages. Every string the user reads goes through L.T(english): the English text is the key,
// and lang\<code>.txt (embedded in the exe) holds its translation. A string with no translation shows in English.
//
// lang\<code>.txt: pairs of lines, the English text, then its translation, with a blank line between pairs. "\n"
// in either stands for a line break; a line starting with # is a comment.
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Ignition
{
    static class L
    {
        /// <summary>The languages offered in Settings: code and own name.</summary>
        public static readonly (string Code, string Name)[] Languages =
        {
            ("en", "English"), ("de", "Deutsch"), ("es", "Español"), ("pt", "Português (Brasil)"), ("fr", "Français"),
            ("it", "Italiano"), ("ru", "Русский"), ("pl", "Polski"), ("tr", "Türkçe"),
        };

        public static string Code { get; private set; } = "en";

        /// <summary>The culture dates are written in: the chosen language's.</summary>
        public static System.Globalization.CultureInfo Culture
        {
            get
            {
                try { return System.Globalization.CultureInfo.GetCultureInfo(Code == "pt" ? "pt-BR" : Code); }
                catch { return System.Globalization.CultureInfo.CurrentCulture; }
            }
        }
        static Dictionary<string, string> map = new Dictionary<string, string>();

        /// <summary>Loads a language (from launcher.ini's <c>language</c>); "auto" or nothing follows Windows' own language.</summary>
        public static void Load(string code)
        {
            code = (code ?? "").Trim().ToLowerInvariant();
            if (code.Length == 0 || code == "auto") code = System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
            if (Array.FindIndex(Languages, l => l.Code == code) < 0) code = "en";
            Code = code;
            map = new Dictionary<string, string>();
            if (code == "en") return;
            try
            {
                using (var s = typeof(L).Assembly.GetManifestResourceStream("lang/" + code + ".txt"))
                {
                    if (s == null) return;
                    using (var r = new StreamReader(s, Encoding.UTF8))
                    {
                        var pair = new List<string>();
                        string line;
                        while (true)
                        {
                            line = r.ReadLine();
                            if (line == null || line.Trim().Length == 0)
                            {
                                if (pair.Count >= 2) map[Unescape(pair[0])] = Unescape(pair[1]);
                                pair.Clear();
                                if (line == null) break;
                                continue;
                            }
                            if (line.StartsWith("#")) continue;
                            pair.Add(line);
                        }
                    }
                }
            }
            catch { map.Clear(); }
        }

        static string Unescape(string s) => s.Replace("\\n", "\n");

        /// <summary>The text in the chosen language.</summary>
        public static string T(string english) => english != null && map.TryGetValue(english, out string t) ? t : english;

        // ---------------------------------------------------------------- letter case

        // Names and abbreviations that keep their own spelling in sentence case (lower case: as written).
        static readonly Dictionary<string, string> Kept = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["fps"] = "FPS", ["amd"] = "AMD", ["nvidia"] = "NVIDIA", ["mb"] = "MB", ["gpu"] = "GPU", ["ok"] = "OK", ["pc"] = "PC",
            ["id"] = "ID", ["dlss"] = "DLSS", ["fsr"] = "FSR", ["readme"] = "README", ["xbox"] = "Xbox", ["playstation"] = "PlayStation", ["discord"] = "Discord",
            ["github"] = "GitHub", ["larp"] = "larp", ["ignition"] = "Ignition", ["dualsense"] = "DualSense", ["fluxer"] = "Fluxer", ["reflex"] = "Reflex",
            ["darner"] = "Darner", ["darners"] = "Darners", ["hdr"] = "HDR", ["dlaa"] = "DLAA", ["rtx"] = "RTX", ["gb"] = "GB",
            ["ev"] = "EV", ["cpu"] = "CPU", ["hud"] = "HUD", ["hd"] = "HD", ["vram"] = "VRAM", ["nis"] = "NIS", ["cas"] = "CAS", ["f"] = "F", ["reshade"] = "ReShade", ["sweetfx"] = "SweetFX",
        };

        // German writes its nouns with a capital: those of the launcher's labels.
        static readonly HashSet<string> GermanNouns = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Stopp", "Ordner", "Tastatur", "Maus", "Controller", "Taste", "Spiel", "Bernstein", "Pink", "Weiß", "Weiss", "Fehlercode",
            "Spielzeit", "Mods", "Mod", "Sprache", "Layout", "Spielen", "Seite", "Quelle", "Standard", "Konsole", "Spielordner",
            "Steuerung", "Spielstände", "Sicherungen", "Shader", "Cache", "Bildrate", "Stream", "Budget", "Eröffnungsanimation",
            "Hintergrundbild", "Bild", "Version", "Updates", "Build", "Grafik", "Beleuchtung", "Lichtstrahlen", "Modus", "Grafikkarte", "Frame", "Generation", "Schrift", "Haftungsausschluss", "Design",
            "Bibliothek", "Dateien", "Lauf", "Schnellzugriff", "Launcher", "Farben", "Klassisch", "Exit", "Rot", "Eigene",
            "Modell", "Gen", "Art", "Schattenaufhellung", "Sondenlicht", "Gesichtsversatz", "Hitzeflimmern", "Vignette", "Zielen",
            "Rasen", "Bildränder", "Grenze", "Grafikspeicher", "Statistikfeld", "Ecke", "Statistik", "Tastentempo", "Karte",
            "Fahrzeug", "Kamera", "Videos", "Pause", "Bildgröße", "Bildgrösse", "Seitenverhältnis", "Texturen",
        };

        /// <summary>A label written in capitals ("GAME FOLDER", or its translation) in sentence case ("Game folder"); text
        /// already in mixed case is left as it is.</summary>
        public static string Sentence(string s)
        {
            if (string.IsNullOrEmpty(s)) return s;
            bool lower = false, letters = false;
            foreach (char c in s) { if (char.IsLower(c)) lower = true; if (char.IsLetter(c)) letters = true; }
            if (lower || !letters) return s;
            var culture = Culture;
            var sb = new StringBuilder(s.Length);
            int i = 0, word = 0;
            while (i < s.Length)
            {
                if (!char.IsLetter(s[i])) { sb.Append(s[i++]); continue; }
                int j = i;
                while (j < s.Length && char.IsLetter(s[j])) j++;
                string w = s.Substring(i, j - i);
                string outW;
                if (Kept.TryGetValue(w, out string kept)) outW = kept;
                else
                {
                    outW = w.ToLower(culture);
                    bool noun = Code == "de" && GermanNouns.Contains(outW);
                    if (word == 0 || noun) outW = char.ToUpper(outW[0], culture) + outW.Substring(1);
                    if (Code == "de" && outW == "Weiss") outW = "Weiß";
                }
                sb.Append(outW);
                word++;
                i = j;
            }
            return sb.ToString();
        }

        /// <summary>The text in the chosen language with {0}, {1} … filled in.</summary>
        public static string F(string english, params object[] args)
        {
            try { return string.Format(T(english), args); }
            catch (FormatException) { return string.Format(english, args); }
        }
    }
}
