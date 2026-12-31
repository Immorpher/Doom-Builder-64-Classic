using System;
using System.Collections.Generic;
using System.Threading;
using CodeImp.DoomBuilder.Geometry;
using CodeImp.DoomBuilder.Map;

namespace CodeImp.DoomBuilder.BuilderModes
{
	// A read-only, per-analysis bounding-volume tree. Final comparisons use the
	// existing SafeDistanceToSq calculation, not an alternative distance metric.
	internal sealed class NearestLinedefIndex
	{
		private const int LEAF_SIZE = 8;
		// Native Doom 64 coordinates fit comfortably inside this range.
		private const float COORDINATE_LIMIT = 65536f;
		// A generous margin for single-precision projection/subtraction rounding
		// in that range. Boxes are lower bounds only, never collision geometry.
		private const float BOUNDS_PADDING = 1f;

		private struct Bounds
		{
			public float minx, miny, maxx, maxy;

			public Bounds(Vector2D a, Vector2D b)
			{
				minx = Math.Min(a.x, b.x) - BOUNDS_PADDING;
				miny = Math.Min(a.y, b.y) - BOUNDS_PADDING;
				maxx = Math.Max(a.x, b.x) + BOUNDS_PADDING;
				maxy = Math.Max(a.y, b.y) + BOUNDS_PADDING;
			}

			public void Include(Bounds other)
			{
				minx = Math.Min(minx, other.minx);
				miny = Math.Min(miny, other.miny);
				maxx = Math.Max(maxx, other.maxx);
				maxy = Math.Max(maxy, other.maxy);
			}

			public float DistanceToSq(Vector2D p)
			{
				float dx = p.x < minx ? minx - p.x : (p.x > maxx ? p.x - maxx : 0f);
				float dy = p.y < miny ? miny - p.y : (p.y > maxy ? p.y - maxy : 0f);
				return dx * dx + dy * dy;
			}
		}

		private struct Entry
		{
			public Linedef line;
			public int order;
			public Bounds bounds;
		}

		private sealed class EntryComparer : IComparer<Entry>
		{
			private readonly bool xaxis;
			public EntryComparer(bool xaxis) { this.xaxis = xaxis; }

			public int Compare(Entry a, Entry b)
			{
				float ac = xaxis ? a.bounds.minx + a.bounds.maxx : a.bounds.miny + a.bounds.maxy;
				float bc = xaxis ? b.bounds.minx + b.bounds.maxx : b.bounds.miny + b.bounds.maxy;
				int c = ac.CompareTo(bc);
				return c != 0 ? c : a.order.CompareTo(b.order);
			}
		}

		private sealed class Node
		{
			public Bounds bounds;
			public int first, count;
			public Node left, right;
		}

		private struct Match
		{
			public Linedef line;
			public int order;
			public float distance;

			public void Consider(Entry entry, Vector2D p)
			{
				float d = entry.line.SafeDistanceToSq(p, true);
				// The old linear scan only replaces the result for a strictly
				// smaller distance. On ties, keep the earliest original line.
				if(d < distance || (line != null && d == distance && entry.order < order))
				{
					line = entry.line;
					order = entry.order;
					distance = d;
				}
			}
		}

		private static readonly EntryComparer comparex = new EntryComparer(true);
		private static readonly EntryComparer comparey = new EntryComparer(false);

		private readonly ICollection<Linedef> lines;
		private readonly Entry[] entries;
		private readonly Entry[] fallback;
		private readonly Node root;

		public NearestLinedefIndex(ICollection<Linedef> lines)
		{
			this.lines = lines;
			List<Entry> indexed = new List<Entry>(lines.Count);
			List<Entry> unbounded = new List<Entry>();
			int order = 0;
			foreach(Linedef line in lines)
			{
				if((order & 255) == 0) Thread.Sleep(0);
				Entry entry = new Entry();
				entry.line = line;
				entry.order = order++;

				// SafeDistanceToSq clamps using LengthInv rather than 0 and 1.
				// With LengthInv outside [0,1], a projected point can be
				// outside the segment. Never discard those lines by box tests.
				float inv = line.LengthInv;
				Vector2D a = line.Start.Position;
				Vector2D b = line.End.Position;
				if(inv >= 0f && inv <= 1f && InRange(a) && InRange(b))
				{
					entry.bounds = new Bounds(a, b);
					indexed.Add(entry);
				}
				else unbounded.Add(entry);
			}
			entries = indexed.ToArray();
			fallback = unbounded.ToArray();
			if(entries.Length > 0) root = Build(0, entries.Length);
		}

		private static bool InRange(Vector2D p)
		{
			return Math.Abs(p.x) <= COORDINATE_LIMIT && Math.Abs(p.y) <= COORDINATE_LIMIT;
		}

		private Node Build(int first, int count)
		{
			// Building happens only on the owning checker thread. Check for
			// cancellation at the larger branches rather than on every leaf.
			if(count >= 128) Thread.Sleep(0);
			Node node = new Node();
			node.first = first;
			node.count = count;
			node.bounds = entries[first].bounds;
			for(int i = first + 1; i < first + count; i++) node.bounds.Include(entries[i].bounds);
			if(count > LEAF_SIZE)
			{
				Bounds b = node.bounds;
				Array.Sort(entries, first, count, b.maxx - b.minx >= b.maxy - b.miny ? comparex : comparey);
				int half = count / 2;
				node.left = Build(first, half);
				node.right = Build(first + half, count - half);
			}
			return node;
		}

		public Linedef Find(Vector2D p)
		{
			// Unusual coordinates outside the range used for the conservative
			// bounds retain the original brute-force behavior.
			if(!InRange(p)) return MapSet.NearestLinedef(lines, p);

			Match best = new Match();
			best.distance = float.MaxValue;
			for(int i = 0; i < fallback.Length; i++) best.Consider(fallback[i], p);
			if(root != null) Search(root, p, root.bounds.DistanceToSq(p), ref best);
			return best.line;
		}

		private void Search(Node node, Vector2D p, float lowerbound, ref Match best)
		{
			// Strictly greater: equal distances may contain an earlier line.
			if(lowerbound > best.distance) return;
			if(node.left == null)
			{
				for(int i = node.first; i < node.first + node.count; i++)
				{
					Entry entry = entries[i];
					if(entry.bounds.DistanceToSq(p) <= best.distance)
						best.Consider(entry, p);
				}
			}
			else
			{
				float leftdistance = node.left.bounds.DistanceToSq(p);
				float rightdistance = node.right.bounds.DistanceToSq(p);
				// Visit the nearer branch first to tighten the best distance.
				// Reuse these bounds rather than recomputing them in Search.
				if(leftdistance <= rightdistance)
				{
					Search(node.left, p, leftdistance, ref best);
					Search(node.right, p, rightdistance, ref best);
				}
				else
				{
					Search(node.right, p, rightdistance, ref best);
					Search(node.left, p, leftdistance, ref best);
				}
			}
		}
	}
}
