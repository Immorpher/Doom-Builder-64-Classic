
#region ================== Copyright (c) 2007 Pascal vd Heiden

/*
 * Copyright (c) 2007 Pascal vd Heiden, www.codeimp.com
 * This program is released under GNU General Public License
 * 
 * This program is distributed in the hope that it will be useful,
 * but WITHOUT ANY WARRANTY; without even the implied warranty of
 * MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
 * GNU General Public License for more details.
 * 
 */

#endregion

#region ================== Namespaces

using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using CodeImp.DoomBuilder.Map;
using CodeImp.DoomBuilder.IO;
using CodeImp.DoomBuilder.Rendering;

#endregion

namespace CodeImp.DoomBuilder.Data
{
	internal sealed class WADReader : DataReader
	{
		#region ================== Constants

		#endregion

		#region ================== Structures

		private struct LumpRange
		{
			public int start;
			public int end;
		}

		#endregion

		#region ================== Variables

		// Source
		private WAD file;
		private bool is_iwad;
		
		// Lump ranges
		private List<LumpRange> spriteranges;
		private List<LumpRange> textureranges;
		
		#endregion

		#region ================== Properties

		public bool IsIWAD { get { return is_iwad; } }

		#endregion

		#region ================== Constructor / Disposer

		// Constructor
		public WADReader(DataLocation dl) : base(dl)
		{
			General.WriteLogLine("Opening WAD resource '" + location.location + "'");

			// Initialize
			file = new WAD(location.location, true);
			is_iwad = (file.Type == WAD.TYPE_IWAD);
			spriteranges = new List<LumpRange>();
			textureranges = new List<LumpRange>();
			
			// Find ranges
			FindRanges(spriteranges, General.Map.Config.SpriteRanges, "sprites");
			FindRanges(textureranges, General.Map.Config.TextureRanges, "textures");

			// We have no destructor
			GC.SuppressFinalize(this);
		}

		// Disposer
		public override void Dispose()
		{
			// Not already disposed?
			if(!isdisposed)
			{
				General.WriteLogLine("Closing WAD resource '" + location.location + "'");

				// Clean up
				file.Dispose();
				
				// Done
				base.Dispose();
			}
		}

		#endregion

		#region ================== Management

		// Return a short name for this data location
		public override string GetTitle()
		{
			return Path.GetFileName(location.location);
		}

		// This suspends use of this resource
		public override void Suspend()
		{
			file.Dispose();
			base.Suspend();
		}

		// This resumes use of this resource
		public override void Resume()
		{
			file = new WAD(location.location, true);
			is_iwad = (file.Type == WAD.TYPE_IWAD);
			base.Resume();
		}

		// This fills a ranges list
		private void FindRanges(List<LumpRange> ranges, IDictionary rangeinfos, string rangename)
		{
			foreach(DictionaryEntry r in rangeinfos)
			{
				// Read start and end
				string rangestart = General.Map.Config.ReadSetting(rangename + "." + r.Key + ".start", "");
				string rangeend = General.Map.Config.ReadSetting(rangename + "." + r.Key + ".end", "");
				if((rangestart.Length > 0) && (rangeend.Length > 0))
				{
					// Find ranges
					int startindex = file.FindLumpIndex(rangestart);
					while(startindex > -1)
					{
						LumpRange range = new LumpRange();
						range.start = startindex;
						range.end = file.FindLumpIndex(rangeend, startindex);
						if(range.end > -1)
						{
							ranges.Add(range);
							startindex = file.FindLumpIndex(rangestart, range.end);
						}
						else
						{
							startindex = -1;
						}
					}
				}
			}
		}
		
		#endregion

		#region ================== Palette

        // villsa
        public override Playpal LoadThingPalette(string palname)
        {
            Lump lump;

            // Error when suspended
            if (issuspended) throw new Exception("Data reader is suspended");

            // Look for a lump named PLAYPAL
            lump = file.FindLump(palname);
            if (lump != null)
            {
                // Read the PLAYPAL from stream
                return new Playpal(new MemoryStream(lump.Stream.ReadAllBytes()));
            }
            else
            {
                // No palette
                return null;
            }
        }

		#endregion

		#region ================== Lumps

		// This returns the data of a lump by name
		public override Stream GetLumpData(string name)
		{
			// Error when suspended
			if(issuspended) throw new Exception("Data reader is suspended");

			Lump lump = file.FindLump(name);
			if(lump != null) return new MemoryStream(lump.Stream.ReadAllBytes());
			return null;
		}

		#endregion

		#region ================== Textures

        // villsa
        private uint HashTextureName(string name)
        {
            return GetTextureNameHash(name);
        }

        // Doom 64 texture name hash (16 bit). Maps only store this hash, not the name.
        internal static uint GetTextureNameHash(string name)
        {
            uint hash = 1315423911;
            int j = 0;

            for (uint i = 0; i < name.Length && name[j] != '\0'; j++, i++)
            {
                string c = (name[j].ToString()).ToUpper();
                hash ^= ((hash << 5) + c[0] + (hash >> 2));
            }

            return hash % 65536;
        }

		// This returns the names of the textures of this WAD in the order the KEX Doom 64 game loads them:
		// the T_START..T_END ranges when present, otherwise the TT_START..TT_END ranges.
		internal List<string> GetTextureNamesInOrder()
		{
			List<string> names = new List<string>();
			if(issuspended) return names;

			List<LumpRange> use = new List<LumpRange>();
			foreach(LumpRange range in textureranges)
				if(string.Equals(file.Lumps[range.start].Name, "T_START", StringComparison.OrdinalIgnoreCase)) use.Add(range);
			if(use.Count == 0) use = textureranges;

			foreach(LumpRange range in use)
				for(int i = range.start + 1; i < range.end; i++)
					if(file.Lumps[i].Length > 0) names.Add(file.Lumps[i].Name);

			return names;
		}

		// This loads the textures
		public override ICollection<ImageData> LoadTextures()
		{
			List<ImageData> images = new List<ImageData>();

			// Error when suspended
			if(issuspended) throw new Exception("Data reader is suspended");

			// Read ranges from configuration
			foreach(LumpRange range in textureranges)
			{
				// Load texture range
				LoadTexturesRange(range.start, range.end, images);
			}
			
            // Resolve the texture hashes read from the map file to texture names. This must only happen
            // while loading the map; on a resources reload the hashes are stale and would undo texture edits.
            if (General.Map.ResolveTextureHashes)
            foreach (Sector s in General.Map.Map.Sectors)
            {
                for (int j = 0; j < General.Map.TextureHashKey.Count; j++)
                {
                    if (s.HashFloor == General.Map.TextureHashKey[j])
                    {
                        s.SetFloorTexture(General.Map.TextureHashName[j]);
                        break;
                    }
                }

                for (int j = 0; j < General.Map.TextureHashKey.Count; j++)
                {
                    if (s.HashCeiling == General.Map.TextureHashKey[j])
                    {
                        s.SetCeilTexture(General.Map.TextureHashName[j]);
                        break;
                    }
                }
            }

            if (General.Map.ResolveTextureHashes)
            foreach (Sidedef sd in General.Map.Map.Sidedefs)
            {
                for (int j = 0; j < General.Map.TextureHashKey.Count; j++)
                {
                    if (sd.HashTexHigh == General.Map.TextureHashKey[j])
                    {
                        if (j == 0)
                        {
                            sd.SetTextureHigh("-");
                            break;
                        }

                        sd.SetTextureHigh(General.Map.TextureHashName[j]);
                        break;
                    }
                }

                for (int j = 0; j < General.Map.TextureHashKey.Count; j++)
                {
                    if (sd.HashTexMid == General.Map.TextureHashKey[j])
                    {
                        if (j == 0)
                        {
                            sd.SetTextureMid("-");
                            break;
                        }

                        sd.SetTextureMid(General.Map.TextureHashName[j]);
                        break;
                    }
                }

                for (int j = 0; j < General.Map.TextureHashKey.Count; j++)
                {
                    if (sd.HashTexLow == General.Map.TextureHashKey[j])
                    {
                        if (j == 0)
                        {
                            sd.SetTextureLow("-");
                            break;
                        }

                        sd.SetTextureLow(General.Map.TextureHashName[j]);
                        break;
                    }
                }
            }

			// Add images to the container-specific texture set
			foreach(ImageData img in images)
				textureset.AddTexture(img);

			// Return result
			return images;
		}
		
		// This loads a range of textures
		private void LoadTexturesRange(int startindex, int endindex, List<ImageData> images)
		{
			// Determine default scale
			float defaultscale = General.Map.Config.DefaultTextureScale;
			
			// Go for all lumps between start and end exclusive
			for(int i = startindex + 1; i < endindex; i++)
			{
				// Lump not zero length?
				if(file.Lumps[i].Length > 0)
				{
                    uint hash;

					// Make the image
					SimpleTextureImage image = new SimpleTextureImage(file.Lumps[i].Name, file.Lumps[i].Name, defaultscale, defaultscale);
					
					// Add image to collection
					images.Add(image);

                    // villsa
                    hash = HashTextureName(file.Lumps[i].Name);
                    if (!General.Map.TextureHashName.Contains(file.Lumps[i].Name))
                    {
                        General.Map.TextureHashKey.Add(hash);
                        General.Map.TextureHashName.Add(file.Lumps[i].Name);
                    }
				}
				else
				{
					// Can't load image without name
					General.ErrorLogger.Add(ErrorType.Error, "Can't load an unnamed texture from lump index " + i + ". Please consider giving names to your resources.");
				}
			}
		}

		// This finds and returns a texture stream
		public override Stream GetTextureData(string pname)
		{
			Lump lump;

			// Error when suspended
			if(issuspended) throw new Exception("Data reader is suspended");

			// Find the lump in ranges
			foreach(LumpRange range in textureranges)
			{
				lump = file.FindLump(pname, range.start, range.end);
				if(lump != null) return new MemoryStream(lump.Stream.ReadAllBytes());
			}

			return null;
		}

        #endregion

		#region ================== Sprite

		// This finds and returns a sprite stream
		public override Stream GetSpriteData(string pname)
		{
			Lump lump;

			// Error when suspended
			if(issuspended) throw new Exception("Data reader is suspended");

			// Find the lump in ranges
			foreach(LumpRange range in spriteranges)
			{
				lump = file.FindLump(pname, range.start, range.end);
				if(lump != null) return new MemoryStream(lump.Stream.ReadAllBytes());
			}

			return null;
		}
		
		// This returns the names of all lumps in the sprite ranges
		public override IEnumerable<string> GetSpriteNames()
		{
			// Error when suspended
			if(issuspended) throw new Exception("Data reader is suspended");

			List<string> names = new List<string>();
			foreach(LumpRange range in spriteranges)
			{
				for(int i = range.start + 1; i < range.end; i++)
					names.Add(file.Lumps[i].Name);
			}

			return names;
		}

		// This checks if the given sprite exists
		public override bool GetSpriteExists(string pname)
		{
			Lump lump;
			
			// Error when suspended
			if(issuspended) throw new Exception("Data reader is suspended");

			// Find the lump in ranges
			foreach(LumpRange range in spriteranges)
			{
				lump = file.FindLump(pname, range.start, range.end);
				if(lump != null) return true;
			}

			return false;
		}
		
		#endregion

	}
}
