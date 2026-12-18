using CodeImp.DoomBuilder.Map;
using CodeImp.DoomBuilder.Rendering;

namespace CodeImp.DoomBuilder.BuilderModes
{
	public class ResultMacroReference : ErrorResult
	{
		public enum Problem
		{
			Missing,
			Empty,
			InvalidData
		}

		private readonly Linedef line;
		private readonly Problem problem;
		private readonly int macro;

		public ResultMacroReference(Linedef line, Problem problem, int count)
		{
			this.line = line;
			this.problem = problem;
			this.macro = line.Action - 255;
			this.viewobjects.Add(line);

			string reference = "Linedef " + line.Index + " (action " + line.Action + ") references Macro " + macro + ". ";
			switch(problem)
			{
				case Problem.Missing:
					this.description = reference + "The compiled MACROS lump contains only " + count +
						" macro slots. This can cause Doom 64 to freeze or crash when loading the map. " +
						"Define the macro in the script editor and compile the scripts successfully, or correct the linedef action.";
					break;

				case Problem.Empty:
					this.description = reference + "This macro's compiled slot has no actions. " +
						"If this is not intentional, define the macro in the script editor and compile the scripts, or correct the linedef action.";
					break;

				default:
					this.description = reference + "The compiled MACROS lump is incomplete or invalid, so the reference cannot be checked. " +
						"Recompile the scripts successfully.";
					break;
			}
		}

		public override string ToString()
		{
			switch(problem)
			{
				case Problem.Missing: return "Linedef " + line.Index + " references missing Macro " + macro;
				case Problem.Empty: return "Linedef " + line.Index + " references empty Macro " + macro;
				default: return "Linedef " + line.Index + " references Macro " + macro + " in invalid MACROS lump";
			}
		}

		public override void PlotSelection(IRenderer2D renderer)
		{
			renderer.PlotLinedef(line, General.Colors.Selection);
			renderer.PlotVertex(line.Start, ColorCollection.VERTICES);
			renderer.PlotVertex(line.End, ColorCollection.VERTICES);
		}
	}
}
