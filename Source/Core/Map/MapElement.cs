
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
using CodeImp.DoomBuilder.Geometry;
using CodeImp.DoomBuilder.Rendering;
using SlimDX.Direct3D9;
using System.Drawing;
using CodeImp.DoomBuilder.IO;

#endregion

namespace CodeImp.DoomBuilder.Map
{
	public abstract class MapElement : IDisposable
	{
		#region ================== Constants

		#endregion

		#region ================== Variables
		
		// List index
		protected int listindex;
		
		// Univeral fields
		private UniFields fields;

        // Not gameplay tags or universal fields. These identities survive the
        // editor's undo stream but are written to a WAD only as FS2 indices.
        private string enhancedidentity = "";
        private List<EnhancedReference> enhancedrefs = new List<EnhancedReference>();
        private string enhancedlabel = "";
        private int enhancedtopclipdensity, enhancedbottomclipdensity;
        private bool enhancedblind, enhancednoblockmap, enhancedmergesides, enhancednoflats, enhancednobsp;
		
		// Marking
		protected bool marked;
		
		// Disposing
		protected bool isdisposed = false;
		
		#endregion
		
		#region ================== Properties

		public int Index { get { return listindex; } internal set { listindex = value; } }
		public UniFields Fields { get { return fields; } }
		public bool Marked { get { return marked; } set { marked = value; } }
		public bool IsDisposed { get { return isdisposed; } }

        public string EnhancedLabel
        {
            get { return enhancedlabel; }
            set { string v = value ?? ""; if(v != enhancedlabel) { BeforePropsChange(); enhancedlabel = v; } }
        }
        public int EnhancedTopClipGridDensity
        {
            get { return enhancedtopclipdensity; }
            set
            {
                if(value < 0 || value > 7) throw new ArgumentOutOfRangeException("value");
                if(value != enhancedtopclipdensity) { BeforePropsChange(); enhancedtopclipdensity = value; }
            }
        }
        public int EnhancedBottomClipGridDensity
        {
            get { return enhancedbottomclipdensity; }
            set
            {
                if(value < 0 || value > 7) throw new ArgumentOutOfRangeException("value");
                if(value != enhancedbottomclipdensity) { BeforePropsChange(); enhancedbottomclipdensity = value; }
            }
        }
        public bool EnhancedBlindToMonsters
        {
            get { return enhancedblind; }
            set { if(value != enhancedblind) { BeforePropsChange(); enhancedblind = value; } }
        }
        public bool EnhancedNoBlockmap
        {
            get { return enhancednoblockmap; }
            set { if(value != enhancednoblockmap) { BeforePropsChange(); enhancednoblockmap = value; } }
        }
        public bool EnhancedMergeSides
        {
            get { return enhancedmergesides; }
            set { if(value != enhancedmergesides) { BeforePropsChange(); enhancedmergesides = value; } }
        }

        public bool EnhancedNoFlats
        {
            get { return enhancednoflats; }
            set { if(value != enhancednoflats) { BeforePropsChange(); enhancednoflats = value; } }
        }
        public bool EnhancedNoBsp
        {
            get { return enhancednobsp; }
            set { if(value != enhancednobsp) { BeforePropsChange(); enhancednobsp = value; } }
        }

        internal string EnhancedIdentity { get { return enhancedidentity; } }
        internal IEnumerable<EnhancedReference> EnhancedReferences { get { return enhancedrefs; } }
        internal bool HasEnhancedReferences { get { return enhancedrefs.Count != 0; } }

        internal void AddEnhancedReference(EnhancedKind kind, MapElement donor)
        {
            if(donor.enhancedidentity.Length == 0)
            {
                donor.BeforePropsChange();
                donor.enhancedidentity = Guid.NewGuid().ToString("N");
            }
            BeforePropsChange();
            enhancedrefs.Add(new EnhancedReference(kind, donor.enhancedidentity));
        }

        internal bool RemoveEnhancedReference(EnhancedReference reference)
        {
            if(!enhancedrefs.Contains(reference)) return false;
            BeforePropsChange();
            return enhancedrefs.Remove(reference);
        }

        // Inherit the relationships, not the donor identity. Each child
        // owns independent reference objects so removing one is not removing
        // the other, and ordinary undo records the change.
        internal void InheritEnhancedReferences(MapElement source)
        {
            if(!source.HasEnhancedReferences) return;
            BeforePropsChange();
            foreach(EnhancedReference reference in source.enhancedrefs)
                enhancedrefs.Add(new EnhancedReference(reference.Kind, reference.Donor));
        }

        // Used only by a full map snapshot. Normal property copies, clipboard
        // pastes and splits must not duplicate another element's identity.
        internal void CopyEnhancedTo(MapElement element)
        {
            element.enhancedidentity = enhancedidentity;
            element.enhancedrefs = new List<EnhancedReference>(enhancedrefs);
        }
		
		#endregion

		#region ================== Constructor / Disposer

		// Constructor
		internal MapElement()
		{
			// Initialize
			fields = new UniFields(this);
		}

		// Disposer
		public virtual void Dispose()
		{
			// Clean up
			fields.Owner = null;
			fields = null;
			
			// Done
			isdisposed = true;
		}

		#endregion

		#region ================== Methods

		// Serialize / deserialize
		internal void ReadWrite(IReadWriteStream s)
		{
			s.rwString(ref enhancedidentity);
            int count = enhancedrefs.Count;
            s.rwInt(ref count);
            if(s.IsWriting)
            {
                foreach(EnhancedReference reference in enhancedrefs)
                {
                    s.wInt((int)reference.Kind);
                    s.wString(reference.Donor);
                }
            }
            else
            {
                enhancedrefs.Clear();
                for(int i = 0; i < count; i++)
                {
                    int kind; string donor;
                    s.rInt(out kind); s.rString(out donor);
                    enhancedrefs.Add(new EnhancedReference((EnhancedKind)kind, donor));
                }
            }
            s.rwString(ref enhancedlabel);
            s.rwInt(ref enhancedtopclipdensity);
            s.rwInt(ref enhancedbottomclipdensity);
            int options = (enhancedblind ? 1 : 0) | (enhancednoblockmap ? 2 : 0) | (enhancedmergesides ? 4 : 0) |
                (enhancednoflats ? 8 : 0) | (enhancednobsp ? 16 : 0);
            s.rwInt(ref options);
            if(!s.IsWriting)
            {
                enhancedblind = (options & 1) != 0;
                enhancednoblockmap = (options & 2) != 0;
                enhancedmergesides = (options & 4) != 0;
                enhancednoflats = (options & 8) != 0;
                enhancednobsp = (options & 16) != 0;
            }
            int c = fields.Count;
			s.rwInt(ref c);

			if(s.IsWriting)
			{
				foreach(KeyValuePair<string, UniValue> f in fields)
				{
					s.wString(f.Key);
					f.Value.ReadWrite(s);
				}
			}
			else
			{
				fields = new UniFields(this, c);
				for(int i = 0; i < c; i++)
				{
					string t; s.rString(out t);
					UniValue v = new UniValue(); v.ReadWrite(s);
					fields.Add(t, v);
				}
			}
		}

		// This copies properties to any other element
		public void CopyPropertiesTo(MapElement element)
		{
			element.fields = new UniFields(this, this.fields);
            // Properties follow normal element copies and splits, but donor
            // identities are still only duplicated by full-map snapshots.
            if(GetType() == element.GetType())
            {
                element.enhancedlabel = enhancedlabel;
                element.enhancedtopclipdensity = enhancedtopclipdensity;
                element.enhancedbottomclipdensity = enhancedbottomclipdensity;
                element.enhancedblind = enhancedblind;
                element.enhancednoblockmap = enhancednoblockmap;
                element.enhancedmergesides = enhancedmergesides;
                element.enhancednoflats = enhancednoflats;
                element.enhancednobsp = enhancednobsp;
            }
		}
		
		// This must implement the call to the undo system to record the change of properties
		protected abstract void BeforePropsChange();
		
		// This is called before the custom fields change
		internal void BeforeFieldsChange()
		{
			BeforePropsChange();
		}
		
		#endregion
	}
}
