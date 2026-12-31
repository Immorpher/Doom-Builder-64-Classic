using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using CodeImp.DoomBuilder.Config;

namespace CodeImp.DoomBuilder.IO
{
	// Clipboard and prefab geometry use the inherited text format, not a UDMF
	// map format. Keep the original managed-field resource and legacy read rules
	// so existing prefabs can still be inserted.
	internal static class GeometryStreamFields
	{
		public static Configuration Create(bool reading)
		{
			Configuration config = new Configuration();
			foreach(string name in General.ThisAssembly.GetManifestResourceNames())
			{
				if(!name.EndsWith("UDMF.cfg", StringComparison.InvariantCultureIgnoreCase)) continue;

				using(Stream data = General.ThisAssembly.GetManifestResourceStream(name))
				using(StreamReader reader = new StreamReader(data, Encoding.ASCII))
					config.InputConfiguration(reader.ReadToEnd());

				GameConfiguration game = General.Map.Config;
				AddFlags(config, "linedef", game.LinedefFlags,
					reading ? game.LinedefFlagsTranslation : null);
				AddFlags(config, "thing", game.ThingFlags,
					reading ? game.ThingFlagsTranslation : null);
				break;
			}
			return config;
		}

		private static void AddFlags(Configuration config, string element,
			IDictionary<string, string> flags, IEnumerable<FlagTranslation> translations)
		{
			string prefix = "managedfields." + element + ".";
			foreach(KeyValuePair<string, string> flag in flags)
				config.WriteSetting(prefix + flag.Key, true);

			// Readers also recognize the legacy aliases. Writers historically
			// write only the configured flags as managed fields.
			if(translations != null)
				foreach(FlagTranslation translation in translations)
					foreach(string field in translation.Fields)
						config.WriteSetting(prefix + field, true);
		}
	}
}
