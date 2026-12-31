using System.Drawing;

namespace CodeImp.DoomBuilder.Geometry
{
	// Accumulate the original min/max coordinates without repeatedly converting
	// to a RectangleF (which stores width/height, not the far edges).
	internal struct GeometryBounds
	{
		private float left, top, right, bottom;

		private GeometryBounds(float left, float top, float right, float bottom)
		{
			this.left = left;
			this.top = top;
			this.right = right;
			this.bottom = bottom;
		}

		internal static GeometryBounds Empty()
		{
			return new GeometryBounds(float.MaxValue, float.MaxValue, float.MinValue, float.MinValue);
		}

		internal GeometryBounds(RectangleF area)
			: this(area.Left, area.Top, area.Right, area.Bottom)
		{
		}

		internal void Include(Vector2D position)
		{
			Include(position.x, position.y);
		}

		internal void Include(float x, float y)
		{
			if(x < left) left = x;
			if(x > right) right = x;
			if(y < top) top = y;
			if(y > bottom) bottom = y;
		}

		internal RectangleF ToRectangle()
		{
			return new RectangleF(left, top, right - left, bottom - top);
		}
	}
}
