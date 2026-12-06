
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
using System.Windows.Forms;
using System.IO;
using System.Reflection;
using System.Threading;
using CodeImp.DoomBuilder.Windows;
using CodeImp.DoomBuilder.IO;
using CodeImp.DoomBuilder.Map;
using CodeImp.DoomBuilder.Rendering;
using CodeImp.DoomBuilder.Geometry;
using CodeImp.DoomBuilder.Editing;
using CodeImp.DoomBuilder.Actions;
using CodeImp.DoomBuilder.Types;
using CodeImp.DoomBuilder.Config;

#endregion

namespace CodeImp.DoomBuilder.BuilderModes
{
	// NOTE: An ErrorChecker may NEVER modify the map, because it runs multithreaded.
	// Do not even change element properties such as 'marked' and 'selected'!
	public class ErrorChecker : IComparable<ErrorChecker>
	{
		#region ================== Variables
		
		private int lastprogress;
		private int totalprogress = -1;
		protected ErrorCheckerAttribute attribs;
		
		#endregion
		
		#region ================== Properties
		
		public int TotalProgress { get { return totalprogress; } }
		
		#endregion
		
		#region ================== Constructor / Destructor
		
		// Constructor
		// Override this to determine and set the total progress
		public ErrorChecker()
		{
			// Initialize
			object[] attrs = this.GetType().GetCustomAttributes(typeof(ErrorCheckerAttribute), true);
			attribs = (ErrorCheckerAttribute)attrs[0];
		}
		
		#endregion
		
		#region ================== Methods
		
		// Override this to run your check
		// Use a Sleep and Try/Catch to handle thread interruption
		public virtual void Run()
		{
			if(totalprogress < 0) throw new InvalidOperationException("You must set the total progress through the SetTotalProgress method before this check can be performed!");
			lastprogress = 0;
		}
		
		// Compute independent items without publishing results from worker threads.
		// The owning checker joins every worker before returning, including on abort.
		protected bool ComputeBatch<T>(T[] output, int count, Func<int, T> compute)
		{
			int workers = Math.Min(Math.Min(4, Math.Max(1, Environment.ProcessorCount / 2)), (count + 127) / 128);
			if(workers <= 1)
			{
				try { for(int i = 0; i < count; i++) { Thread.Sleep(0); output[i] = compute(i); } }
				catch(ThreadInterruptedException) { return false; }
				return true;
			}

			int next = -1;
			int stop = 0;
			Exception failure = null;
			object failurelock = new object();
			List<Thread> threads = new List<Thread>();
			bool cancelled = false;
			try
			{
				for(int w = 0; w < workers; w++)
				{
					Thread worker = new Thread(delegate()
					{
						try
						{
							while(Interlocked.CompareExchange(ref stop, 0, 0) == 0)
							{
								int i = Interlocked.Increment(ref next);
								if(i >= count) break;
								output[i] = compute(i);
							}
						}
						catch(Exception ex)
						{
							lock(failurelock) { if(failure == null) failure = ex; }
							Interlocked.Exchange(ref stop, 1);
						}
					});
					worker.IsBackground = true;
					worker.Priority = ThreadPriority.BelowNormal;
					worker.Start();
					threads.Add(worker);
				}
				foreach(Thread worker in threads) worker.Join();
			}
			catch(ThreadInterruptedException) { cancelled = true; }
			finally
			{
				Interlocked.Exchange(ref stop, 1);
				foreach(Thread worker in threads)
				{
					while(worker.IsAlive)
					{
						try { worker.Join(); }
						catch(ThreadInterruptedException) { cancelled = true; }
					}
				}
			}
			if(cancelled) return false;
			if(failure != null)
			{
				// Retry on the original checker thread; never publish partial batches.
				try { for(int i = 0; i < count; i++) { Thread.Sleep(0); output[i] = compute(i); } }
				catch(ThreadInterruptedException) { return false; }
			}
			return true;
		}

		// This submits a result to show in the results list
		protected void SubmitResult(ErrorResult result)
		{
			BuilderPlug.Me.ErrorCheckForm.SubmitResult(result);
		}
		
		// This reports a change in progress
		protected void AddProgress(int amount)
		{
			// Make changes
			if(amount < 0) amount = 0;
			if((lastprogress + amount) > totalprogress) throw new InvalidOperationException("Cannot exceed total progress amount!");
			lastprogress += amount;
			BuilderPlug.Me.ErrorCheckForm.AddProgressValue(amount);
		}
		
		// This sets the total progress
		protected void SetTotalProgress(int totalprogress)
		{
			if(totalprogress < 0) throw new ArgumentOutOfRangeException("Total progress cannot be less than zero!");
			this.totalprogress = totalprogress;
		}
		
		// This is for sorting by cost
		public int CompareTo(ErrorChecker other)
		{
			return (other.attribs.Cost - this.attribs.Cost);
		}
		
		#endregion
	}
}
