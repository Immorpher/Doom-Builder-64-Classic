using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using CodeImp.DoomBuilder.Map;

namespace CodeImp.DoomBuilder.Windows
{
    // Separate from native flags and effects: shown only in Doom 64 Enhanced.
    internal sealed class EnhancedPropertiesPanel : ThemeGroupBox
    {
        private readonly List<MapElement> elements = new List<MapElement>();
        private readonly TextBox labelText = new TextBox();
        private readonly CheckBox replaceLabels = new CheckBox { AutoSize = true, Text = "Replace labels" };
        private readonly ComboBox bottomDensity = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        private readonly ComboBox density = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        private readonly CheckBox blind = new CheckBox { AutoSize = true, ThreeState = true, Text = "Blind to Monsters" };
        private readonly CheckBox noBlockmap = new CheckBox { AutoSize = true, ThreeState = true, Text = "No Blockmap" };
        private readonly CheckBox mergeSides = new CheckBox { AutoSize = true, ThreeState = true, Text = "Merge Sides" };
        private readonly CheckBox noFlats = new CheckBox { AutoSize = true, ThreeState = true, Text = "No Flats" };
        private readonly CheckBox noBsp = new CheckBox { AutoSize = true, ThreeState = true, Text = "No BSP" };
        private bool mixedLabels, labelChanged;

        public static EnhancedPropertiesPanel Attach<T>(Form form, Button ok, ICollection<T> selection) where T : MapElement
        {
            if(selection.Count == 0) return null;
            EnhancedPropertiesPanel panel = new EnhancedPropertiesPanel();
            foreach(T element in selection) panel.elements.Add(element);
            panel.Initialize(form, ok);
            return panel;
        }

        private EnhancedPropertiesPanel() { }

        private static CheckState State(List<MapElement> list, Func<MapElement, bool> get)
        {
            bool first = get(list[0]);
            foreach(MapElement e in list)
                if(get(e) != first) return CheckState.Indeterminate;
            return first ? CheckState.Checked : CheckState.Unchecked;
        }

        private void Initialize(Form form, Button ok)
        {
            Text = "Enhanced";
            Font = form.Font;
            MapElement first = elements[0];
            foreach(MapElement e in elements)
                if(e.EnhancedLabel != first.EnhancedLabel) mixedLabels = true;
            labelText.Text = mixedLabels ? "" : first.EnhancedLabel;
            labelText.TextChanged += delegate
            {
                labelChanged = true;
                if(mixedLabels) replaceLabels.Checked = true;
            };
            replaceLabels.Checked = false;

            int gap = Math.Max(6, ok.Height / 3);
            int rowHeight = Math.Max(labelText.PreferredHeight, ok.Height);
            int left = gap * 2;
            int top = Font.Height + gap;
            int width = form.ClientSize.Width - gap * 2;
            int labelWidth = TextRenderer.MeasureText(first is Sector ? "Bottom Clip Grid Density" : "Clip Grid Density", Font).Width + gap;
            Label labelCaption = new Label { AutoSize = true, Text = "Label", Location = new Point(left, top + 3) };
            Controls.Add(labelCaption);
            labelText.Location = new Point(left + labelWidth, top);
            labelText.Width = width - labelText.Left - left -
                (mixedLabels ? TextRenderer.MeasureText(replaceLabels.Text, Font).Width + 5 * gap : 0);
            Controls.Add(labelText);
            if(mixedLabels)
            {
                replaceLabels.Location = new Point(labelText.Right + gap, top + 2);
                Controls.Add(replaceLabels);
            }
            bool isSector = first is Sector;
            bool isLine = first is Linedef;
            if(isSector || isLine)
            {
                top += rowHeight + gap;
                if(isSector)
                {
                    Controls.Add(new Label { AutoSize = true, Text = "Top Clip Grid Density", Location = new Point(left, top + 3) });
                    density.Items.AddRange(new object[] {
                        "0 - None", "1 - Very coarse (128)", "2 - Coarse (64)", "3 - Medium (32)",
                        "4 - Fine (16)", "5 - Very fine (8)", "6 - Ultra fine (4)", "7 - Maximum (2)"
                    });
                    int selected = first.EnhancedTopClipGridDensity;
                    foreach(MapElement e in elements)
                        if(e.EnhancedTopClipGridDensity != selected) { selected = -1; break; }
                    density.SelectedIndex = selected;
                    density.Location = new Point(left + labelWidth, top);
                    density.Width = TextRenderer.MeasureText("1 - Very coarse (128)", Font).Width + 4 * gap;
                    Controls.Add(density);
                    // Keep both face controls on one row whenever the scaled dialog can fit them.
                    int bottomLeft = density.Right + 2 * gap;
                    if(bottomLeft + labelWidth + density.Width + left > width)
                    {
                        top += rowHeight + gap;
                        bottomLeft = left;
                    }
                    Controls.Add(new Label { AutoSize = true, Text = "Bottom Clip Grid Density", Location = new Point(bottomLeft, top + 3) });
                    bottomDensity.Items.AddRange(new object[] {
                        "0 - None", "1 - Very coarse (128)", "2 - Coarse (64)", "3 - Medium (32)",
                        "4 - Fine (16)", "5 - Very fine (8)", "6 - Ultra fine (4)", "7 - Maximum (2)"
                    });
                    selected = first.EnhancedBottomClipGridDensity;
                    foreach(MapElement e in elements)
                        if(e.EnhancedBottomClipGridDensity != selected) { selected = -1; break; }
                    bottomDensity.SelectedIndex = selected;
                    bottomDensity.Location = new Point(bottomLeft + labelWidth, top);
                    bottomDensity.Width = density.Width;
                    Controls.Add(bottomDensity);
                    blind.CheckState = State(elements, e => e.EnhancedBlindToMonsters);
                    noFlats.CheckState = State(elements, e => e.EnhancedNoFlats);
                    int blindLeft = bottomDensity.Right + 2 * gap;
                    int blindTop = bottomDensity.Top;
                    if(blindLeft + blind.GetPreferredSize(Size.Empty).Width + gap + noFlats.GetPreferredSize(Size.Empty).Width + left > width)
                    {
                        top += rowHeight + gap;
                        blindLeft = left;
                        blindTop = top;
                    }
                    blind.Location = new Point(blindLeft, blindTop + 2);
                    Controls.Add(blind);
                    noFlats.Location = new Point(blindLeft + blind.GetPreferredSize(Size.Empty).Width + 2 * gap, blindTop + 2);
                    Controls.Add(noFlats);
                }
                else
                {
                    noBlockmap.CheckState = State(elements, e => e.EnhancedNoBlockmap);
                    mergeSides.CheckState = State(elements, e => e.EnhancedMergeSides);
                    noBlockmap.Location = new Point(left, top + 2);
                    mergeSides.Location = new Point(left + TextRenderer.MeasureText(noBlockmap.Text, Font).Width + 5 * gap, top + 2);
                    Controls.Add(noBlockmap);
                    Controls.Add(mergeSides);
                    noBsp.CheckState = State(elements, e => e.EnhancedNoBsp);
                    int bspLeft = mergeSides.Left + mergeSides.GetPreferredSize(Size.Empty).Width + 2 * gap;
                    if(bspLeft + noBsp.GetPreferredSize(Size.Empty).Width + left > width)
                    {
                        bspLeft = left;
                        top += rowHeight + gap;
                    }
                    noBsp.Location = new Point(bspLeft, top + 2);
                    Controls.Add(noBsp);
                }
            }
            // Existing OK/Cancel buttons are bottom-anchored. Insert the new
            // group above them, using the dialog's already-scaled measurements.
            int oldButtonTop = ok.Top;
            Height = top + rowHeight + gap;
            Width = width;
            Location = new Point(gap, oldButtonTop);
            Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Bottom;
            // Preserve existing content geometry: some native groups stretch
            // vertically when the form grows, which would overlap the new panel.
            Dictionary<Control, AnchorStyles> anchors = new Dictionary<Control, AnchorStyles>();
            foreach(Control control in form.Controls)
            {
                if(control == ok || control == form.CancelButton as Control) continue;
                anchors.Add(control, control.Anchor);
                control.Anchor = AnchorStyles.Top | AnchorStyles.Left;
            }
            form.ClientSize = new Size(form.ClientSize.Width, form.ClientSize.Height + Height + gap);
            foreach(KeyValuePair<Control, AnchorStyles> entry in anchors)
                entry.Key.Anchor = entry.Value;
            form.Controls.Add(this);
            BringToFront();
        }

        public void Apply()
        {
            // The enclosing dialog already validated native fields and opened
            // its ordinary undo transaction. Mixed values remain unchanged.
            foreach(MapElement e in elements)
            {
                if((!mixedLabels && labelChanged) || (mixedLabels && replaceLabels.Checked))
                    e.EnhancedLabel = labelText.Text;
                if(e is Sector)
                {
                    if(density.SelectedIndex >= 0) e.EnhancedTopClipGridDensity = density.SelectedIndex;
                    if(bottomDensity.SelectedIndex >= 0) e.EnhancedBottomClipGridDensity = bottomDensity.SelectedIndex;
                    if(blind.CheckState != CheckState.Indeterminate)
                        e.EnhancedBlindToMonsters = blind.Checked;
                    if(noFlats.CheckState != CheckState.Indeterminate) e.EnhancedNoFlats = noFlats.Checked;
                }
                if(e is Linedef)
                {
                    if(noBlockmap.CheckState != CheckState.Indeterminate)
                        e.EnhancedNoBlockmap = noBlockmap.Checked;
                    if(mergeSides.CheckState != CheckState.Indeterminate)
                        e.EnhancedMergeSides = mergeSides.Checked;
                    if(noBsp.CheckState != CheckState.Indeterminate) e.EnhancedNoBsp = noBsp.Checked;
                }
            }
        }
    }
}
