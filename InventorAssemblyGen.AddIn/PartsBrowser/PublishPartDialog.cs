// Publish dialog of the Parts Browser: shows the guessed part number and names for a downloaded CAD
// file, lets the person edit them, and turns them into publish_to_content_center arguments.
#nullable enable
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Windows.Forms;
using InventorAssemblyGen.Core.Mcp.Bridge;
using Inv = Inventor;
using static InventorAssemblyGen.AddIn.Bridge.InvHelp;

namespace InventorAssemblyGen.AddIn.PartsBrowser
{
    internal sealed class PublishPartDialog : Form
    {
        private readonly string _source;
        private readonly TextBox _partNumber, _family, _designation, _description, _manufacturer, _category;
        private readonly ComboBox _material = new ComboBox { DropDownStyle = ComboBoxStyle.DropDown, Dock = DockStyle.Fill, AutoCompleteMode = AutoCompleteMode.SuggestAppend, AutoCompleteSource = AutoCompleteSource.ListItems };
        private readonly CheckBox _inch = new CheckBox { Text = "Inch part (unchecked = metric)", AutoSize = true };

        public PublishPartDialog(Inv.Application app, string source, VendorPartGuess guess)
        {
            _source = source;
            Text = "Publish to Content Center";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            Padding = new Padding(10);

            var grid = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Dock = DockStyle.Fill };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 380));
            TextBox Row(string label, string value)
            {
                var box = new TextBox { Text = value, Dock = DockStyle.Fill };
                Add(label, box);
                return box;
            }
            void Add(string label, Control control)
            {
                grid.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 6, 8, 0) });
                grid.Controls.Add(control);
            }

            Add("File", new Label { Text = Path.GetFileName(source), AutoSize = true, Margin = new Padding(3, 6, 0, 0) });
            _partNumber = Row("Part number", guess.PartNumber);
            _family = Row("Family name", guess.Family);
            _designation = Row("Designation (size)", guess.PartNumber);
            _description = Row("Description", guess.Description);
            _manufacturer = Row("Manufacturer", guess.Manufacturer);
            Add("Material", _material);
            _category = Row("Category", ContentFamilyXml.OtherParts.DisplayName);
            Add(string.Empty, _inch);
            grid.Controls.Add(new Label());
            grid.Controls.Add(new Label
            {
                Text = "Library: " + ContentFamilyXml.StavrosLibraryName + ". Category is an existing Content Center category, e.g. Other Parts or Fasteners > Bolts.",
                AutoSize = true, MaximumSize = new Size(380, 0), ForeColor = SystemColors.GrayText
            });

            foreach (string m in Materials(app))
                _material.Items.Add(m);
            _material.Text = "Generic";
            _partNumber.TextChanged += (s, e) =>
            {
                // Keep the derived names in step while the person has not changed them.
                string old = (string?)_partNumber.Tag ?? guess.PartNumber;
                if (_designation.Text == old)
                    _designation.Text = _partNumber.Text;
                if (_family.Text.EndsWith(old, StringComparison.Ordinal))
                    _family.Text = _family.Text.Substring(0, _family.Text.Length - old.Length) + _partNumber.Text;
                _partNumber.Tag = _partNumber.Text;
            };

            var ok = new Button { Text = "Publish", DialogResult = DialogResult.OK, AutoSize = true };
            var cancel = new Button { Text = "Keep file only", DialogResult = DialogResult.Cancel, AutoSize = true };
            var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(0, 8, 0, 0) };
            buttons.Controls.Add(cancel);
            buttons.Controls.Add(ok);
            AcceptButton = ok;
            CancelButton = cancel;
            Controls.Add(grid);
            Controls.Add(buttons);
            ok.Click += (s, e) =>
            {
                if (_partNumber.Text.Trim().Length == 0 || _family.Text.Trim().Length == 0)
                {
                    MessageBox.Show(this, "Part number and family name are needed.", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    DialogResult = DialogResult.None;
                }
            };
        }

        /// <summary>publish_to_content_center arguments from the dialog.</summary>
        public JsonObject Arguments()
        {
            string[] path = _category.Text.Split(new[] { '>', '/', '\\' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var args = new JsonObject
            {
                ["source"] = _source,
                ["part_number"] = _partNumber.Text.Trim(),
                ["family"] = _family.Text.Trim(),
                ["designation"] = _designation.Text.Trim().Length > 0 ? _designation.Text.Trim() : _partNumber.Text.Trim(),
                ["description"] = _description.Text.Trim(),
                ["manufacturer"] = _manufacturer.Text.Trim(),
                ["material"] = _material.Text.Trim().Length > 0 ? _material.Text.Trim() : "Generic",
                ["category_path"] = new JsonArray((path.Length > 0 ? path : new[] { ContentFamilyXml.OtherParts.DisplayName }).Select(p => (JsonNode)JsonValue.Create(p)!).ToArray()),
                ["inch"] = _inch.Checked,
                ["overwrite"] = true,
            };
            return args;
        }

        /// <summary>Material names of the active material library (falls back to a short list).</summary>
        private static IEnumerable<string> Materials(Inv.Application app)
        {
            var names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            Safe(() =>
            {
                foreach (Inv.Asset asset in app.ActiveMaterialLibrary.MaterialAssets)
                    names.Add(asset.DisplayName);
                return true;
            }, false);
            if (names.Count == 0)
                names.UnionWith(new[] { "Generic", "Steel", "Steel, Alloy", "Steel, Mild", "Stainless Steel", "Aluminum 6061", "Brass, Soft Yellow", "Nylon-6/6" });
            return names;
        }
    }
}
