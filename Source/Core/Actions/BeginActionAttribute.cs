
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
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Text;
using System.Reflection;

#endregion

namespace CodeImp.DoomBuilder.Actions
{
	// This binds a method to an action which is then called when the action is started.
	public class BeginActionAttribute : ActionAttribute
	{
		// This binds a method to an action which is then called when the action is started.
		// action: The action name as defined in Actions.cfg resource.
		public BeginActionAttribute(string action) : base(action)
		{
		}
	}
}
