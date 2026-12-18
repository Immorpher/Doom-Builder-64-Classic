using System;
using System.IO;
using System.Threading;
using CodeImp.DoomBuilder.Map;

namespace CodeImp.DoomBuilder.BuilderModes
{
	// The game uses the compiled MACROS lump, not the editable SCRIPTS lump.
	[ErrorChecker("Check macro references", true, 50)]
	public class CheckMacroReferences : ErrorChecker
	{
		private const int PROGRESS_STEP = 1000;
		private const int FIRST_MACRO_ACTION = 256;
		private const int LAST_MACRO_ACTION = 511;

		public CheckMacroReferences()
		{
			SetTotalProgress(General.Map.Map.Linedefs.Count / PROGRESS_STEP);
		}

		// Return the number of actions in each compiled slot, or null if the
		// table is truncated or otherwise cannot be read. Empty lumps are valid
		// for maps without macros.
		internal static int[] ReadMacroSlots(byte[] data)
		{
			if(data == null || data.Length == 0) return new int[0];
			if(data.Length < 4) return null;

			int count = BitConverter.ToUInt16(data, 0);
			if(count > LAST_MACRO_ACTION - FIRST_MACRO_ACTION + 1) return null;

			int[] slots = new int[count];
			int pos = 4;
			for(int i = 0; i < count; i++)
			{
				if(data.Length - pos < 2) return null;
				int actions = BitConverter.ToUInt16(data, pos);
				pos += 2;

				// Each action is three shorts, plus a terminating entry.
				int bytes = (actions + 1) * 6;
				if(data.Length - pos < bytes) return null;

				slots[i] = actions;
				pos += bytes;
			}

			return slots;
		}

		public override void Run()
		{
			if(!General.Map.FormatInterface.InDoom64Mode)
			{
				if(TotalProgress > 0) AddProgress(TotalProgress);
				return;
			}

			int[] slots;
			using(MemoryStream macros = General.Map.GetLumpData("MACROS"))
				slots = ReadMacroSlots(macros == null ? null : macros.ToArray());

			int progress = 0;
			foreach(Linedef l in General.Map.Map.Linedefs)
			{
				// Doom64MapSetIO already separates activation flags from Action.
				if(l.Action >= FIRST_MACRO_ACTION && l.Action <= LAST_MACRO_ACTION)
				{
					int slot = l.Action - FIRST_MACRO_ACTION;
					if(slots == null)
						SubmitResult(new ResultMacroReference(l, ResultMacroReference.Problem.InvalidData, 0));
					else if(slot >= slots.Length)
						SubmitResult(new ResultMacroReference(l, ResultMacroReference.Problem.Missing, slots.Length));
					else if(slots[slot] == 0)
						SubmitResult(new ResultMacroReference(l, ResultMacroReference.Problem.Empty, slots.Length));
				}

				try { Thread.Sleep(0); }
				catch(ThreadInterruptedException) { return; }

				if(++progress % PROGRESS_STEP == 0) AddProgress(1);
			}
		}
	}
}
