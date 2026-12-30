#region ================== Copyright

/*
 * Doom 64 sky definitions.
 *
 * A flat is a sky when the engine does not draw it as a plane: the stock Doom 64 engine treats every flat
 * from F_SKYA onward as a sky (see P_LoadSectors in DOOM64-RE), and the KEX Doom 64 Remaster defines the
 * skies in the SKYDEFS lump with "sky F_SKYx { ... }" blocks. This class reads those block names.
 */

#endregion

#region ================== Namespaces

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

#endregion

namespace CodeImp.DoomBuilder.Data
{
	public static class SkyDefs
	{
		// Flats with this prefix are always skies (F_SKYA .. F_SKYK in the stock IWAD)
		public const string STOCK_PREFIX = "F_SKY";

		private static readonly Regex commentsregex = new Regex(@"//[^\r\n]*|/\*.*?\*/", RegexOptions.Singleline | RegexOptions.Compiled);
		private static readonly Regex skyregex = new Regex(@"(?<![\w])sky\s+""?([^\s""{}]+)""?\s*\{", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public sealed class Definition
        {
            public string Pic = "", BackPic = "";
            public int BaseColor = unchecked((int)0xff000000), HighColor = unchecked((int)0xff000000), LowColor = unchecked((int)0xff000000), FogColor = unchecked((int)0xff000000);
            public int FogFactor = 985;
            public bool Cloud, Fire, Thunder, Void, FadeInBackground;
        }

        // Errors of the last Parse call (one line per skipped sky block)
        public static readonly List<string> LastErrors = new List<string>();

        // A sky block that cannot be read is skipped, so that one bad entry does not remove every other sky.
        // What went wrong is listed in LastErrors.
        public static Dictionary<string, Definition> Parse(string text)
        {
            LastErrors.Clear();
            var result = new Dictionary<string, Definition>(StringComparer.OrdinalIgnoreCase);
            var tokens = new List<string>();
            foreach(Match m in Regex.Matches(commentsregex.Replace(text ?? "", " "), "\"[^\"]*\"|[{}=]|[^\\s{}=\"]+|\""))
                tokens.Add(m.Value.Trim('"'));
            int i = 0;
            while(i < tokens.Count)
            {
                string name = "?";
                try
                {
                    if(!string.Equals(Take(tokens, ref i), "sky", StringComparison.OrdinalIgnoreCase)) throw new FormatException("Expected sky");
                    name = Take(tokens, ref i);
                    if(Take(tokens, ref i) != "{") throw new FormatException("Expected sky block");
                }
                catch(FormatException e)
                {
                    // Cannot even find the next block
                    LastErrors.Add("sky " + name + ": " + e.Message);
                    break;
                }
                int blockstart = i;
                try
                {
                    var d = new Definition();
                    while(true)
                    {
                        string key = Take(tokens, ref i).ToLowerInvariant();
                        if(key == "}") break;
                        switch(key)
                        {
                            case "cloud": d.Cloud = true; continue;
                            case "fire": d.Fire = true; continue;
                            case "thunder": d.Thunder = true; continue;
                            case "void": d.Void = true; continue;
                            case "fadeinbackground": d.FadeInBackground = true; continue;
                        }
                        if(Take(tokens, ref i) != "=") throw new FormatException("Expected = after " + key);
                        switch(key)
                        {
                            case "pic": d.Pic = Take(tokens, ref i); break;
                            case "backpic": d.BackPic = Take(tokens, ref i); break;
                            case "fogfactor": d.FogFactor = int.Parse(Take(tokens, ref i), CultureInfo.InvariantCulture); break;
                            case "basecolor": d.BaseColor = ReadColor(tokens, ref i); break;
                            case "highcolor": d.HighColor = ReadColor(tokens, ref i); break;
                            case "lowcolor": d.LowColor = ReadColor(tokens, ref i); break;
                            case "fogcolor": d.FogColor = ReadColor(tokens, ref i); break;
                            default: throw new FormatException("Unknown sky property " + key);
                        }
                    }
                    result[name] = d;
                }
                catch(Exception e)
                {
                    LastErrors.Add("sky " + name + ": " + e.Message);

                    // Skip to the end of this block and go on with the next one
                    i = blockstart;
                    while(i < tokens.Count && tokens[i] != "}") i++;
                    i++;
                }
            }
            return result;
        }

        private static string Take(List<string> tokens, ref int i)
        {
            if(i >= tokens.Count) throw new FormatException("Unexpected end of SKYDEFS");
            return tokens[i++];
        }

        // A color is three hex bytes ("0 40 40"). Some SKYDEFS write it as one packed RRGGBB value ("A0ADB1").
        // A channel written with too many digits ("8 238 238") is cut down to its low byte, which is what a
        // C-style parser does with the same text, instead of making the whole sky unreadable.
        private static int ReadColor(List<string> tokens, ref int i)
        {
            int c = unchecked((int)0xff000000);
            string first = Take(tokens, ref i);

            // Packed form: a long value that is followed by the next property instead of two more channels
            if(first.Length > 2 && (i >= tokens.Count || IsPropertyStart(tokens, i)))
            {
                uint packed = uint.Parse(first, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                return c | (int)(packed & 0xffffff);
            }
            c |= Channel(first) << 16;
            for(int shift = 8; shift >= 0; shift -= 8)
                c |= Channel(Take(tokens, ref i)) << shift;
            return c;
        }

        private static int Channel(string token)
        {
            return (int)(uint.Parse(token, NumberStyles.HexNumber, CultureInfo.InvariantCulture) & 0xff);
        }

        // True when the token starts a new "key =" property, a flag word or the end of the block
        private static bool IsPropertyStart(List<string> tokens, int i)
        {
            string t = tokens[i].ToLowerInvariant();
            if(t == "}" || t == "cloud" || t == "fire" || t == "thunder" || t == "void" || t == "fadeinbackground") return true;
            return i + 1 < tokens.Count && tokens[i + 1] == "=";
        }

		// Returns the names of the skies defined in SKYDEFS text
		public static List<string> ParseNames(string text)
		{
			List<string> names = new List<string>();
			if(string.IsNullOrEmpty(text)) return names;

			text = commentsregex.Replace(text, " ");
			foreach(Match m in skyregex.Matches(text))
				names.Add(m.Groups[1].Value);
			return names;
		}

		// True when the name is a stock sky flat
		public static bool IsStockSky(string name)
		{
			return !string.IsNullOrEmpty(name) && name.StartsWith(STOCK_PREFIX, StringComparison.OrdinalIgnoreCase);
		}
	}
}
