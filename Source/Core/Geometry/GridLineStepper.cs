using System;
using System.Drawing;

namespace CodeImp.DoomBuilder.Geometry
{
	// Advances through grid cells in the original order. The caller handles
	// clipping, the first cell, and what to do with each visited cell.
	internal struct GridLineStepper
	{
		private readonly Point end;
		private readonly int dirx, diry;
		private readonly float deltax, deltay;
		private float posx, posy;

		internal GridLineStepper(Point start, Point end, Vector2D v1, Vector2D v2,
			int blocksize, bool guardzero)
		{
			this.end = end;
			dirx = Math.Sign(v2.x - v1.x);
			diry = Math.Sign(v2.y - v1.y);
			float cl = start.X * blocksize;
			float cr = (start.X + 1) * blocksize;
			float ct = start.Y * blocksize;
			float cb = (start.Y + 1) * blocksize;

			if(guardzero && dirx == 0)
			{
				posx = deltax = float.MaxValue;
			}
			else if(dirx >= 0)
			{
				posx = (cr - v1.x) / (v2.x - v1.x);
				deltax = blocksize / (v2.x - v1.x);
			}
			else
			{
				posx = (v1.x - cl) / (v1.x - v2.x);
				deltax = blocksize / (v1.x - v2.x);
			}

			if(guardzero && diry == 0)
			{
				posy = deltay = float.MaxValue;
			}
			else if(diry >= 0)
			{
				posy = (cb - v1.y) / (v2.y - v1.y);
				deltay = blocksize / (v2.y - v1.y);
			}
			else
			{
				posy = (v1.y - ct) / (v1.y - v2.y);
				deltay = blocksize / (v1.y - v2.y);
			}
		}

		internal bool MoveNext(ref Point pos)
		{
			if(pos == end) return false;
			// Equal offsets step vertically first, as in both original grids.
			if(posx < posy)
			{
				posx += deltax;
				if(pos.X != end.X) pos.X += dirx;
			}
			else
			{
				posy += deltay;
				if(pos.Y != end.Y) pos.Y += diry;
			}
			return true;
		}
	}
}
