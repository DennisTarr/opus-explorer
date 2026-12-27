using OpusExplorer.Core;

namespace OpusExplorer.App;

/// <summary>The lines of the advanced search.</summary>
internal sealed class ConditionList : UserControl
{
    private static readonly string[] Fields = ["Name", "File type", "Folder path", "Size", "Modified", "Attributes", "Kind", "Text in file"];
    private static readonly string[] Hints = ["", ".iso; .img", "", "500 KB, 1.5 GB", "24.12.2026, 2026-12, yesterday, 7 days", "r a h s c e", "file or folder", ""];

    private sealed class Line : Panel
    {
        public readonly ComboBox Join = Choice(0, 52, "And", "Or"), Field = Choice(118, 110, Fields), Test = Choice(234, 130);
        public readonly CheckBox Not = new() { Text = "Not", Bounds = new Rectangle(62, 2, 50, 22) };
        public readonly TextBox Value = new() { Bounds = new Rectangle(370, 1, 300, 24) };
        public readonly Button Remove = new() { Text = "✕", Bounds = new Rectangle(678, 0, 28, 25) };

        public Line(FindCondition c)
        {
            Height = 28;
            Width = 720;
            Controls.AddRange([Join, Not, Field, Test, Value, Remove]);
            Field.SelectedIndexChanged += (_, _) => ShowTests(null);
            Join.SelectedIndex = c.Or ? 1 : 0;
            Not.Checked = c.Not;
            Field.SelectedIndex = (int)c.Field;
            ShowTests(c.Test);
            Value.Text = c.Value;
        }

        private static ComboBox Choice(int x, int width, params string[] items)
        {
            var box = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Bounds = new Rectangle(x, 1, width, 24) };
            box.Items.AddRange(items);
            return box;
        }

        private FindTest[] Tests => FindCondition.TestsFor((FindField)Field.SelectedIndex);

        private void ShowTests(FindTest? wanted)
        {
            bool date = Field.SelectedIndex == (int)FindField.Modified;
            Test.Items.Clear();
            Test.Items.AddRange(Tests.Select(t => (object)(t switch
            {
                FindTest.Contains => "contains", FindTest.Is => date ? "on / in" : "is", FindTest.Pattern => "matches * and ?", FindTest.Regex => "regular expression",
                FindTest.Greater => date ? "after" : "greater than", _ => date ? "before" : "less than",
            })).ToArray());
            Test.SelectedIndex = wanted is { } w ? Math.Max(0, Array.IndexOf(Tests, w)) : 0;
            Value.PlaceholderText = Hints[Field.SelectedIndex];
        }

        public FindCondition Condition => new(Join.SelectedIndex == 1, Not.Checked, (FindField)Field.SelectedIndex, Tests[Test.SelectedIndex], Value.Text);
    }

    private readonly List<Line> _lines = [];
    private readonly Button _add = new() { Text = "Add condition", Size = new Size(110, 25) };

    public ConditionList()
    {
        AutoScroll = true;
        Controls.Add(_add);
        _add.Click += (_, _) => { Add(new FindCondition(false, false, FindField.Name, FindTest.Contains, "")); _lines[^1].Value.Focus(); };
    }

    public List<FindCondition> Conditions => _lines.Select(l => l.Condition).ToList();

    public void Set(IEnumerable<FindCondition> conditions)
    {
        foreach (var line in _lines) line.Dispose();
        _lines.Clear();
        foreach (var c in conditions) Add(c);
        if (_lines.Count == 0) Add(new FindCondition(false, false, FindField.Name, FindTest.Contains, ""));
    }

    private void Add(FindCondition condition)
    {
        var line = new Line(condition);
        line.Remove.Click += (_, _) => { _lines.Remove(line); Place(); BeginInvoke(line.Dispose); };
        _lines.Add(line);
        Controls.Add(line);
        Place();
    }

    private void Place()
    {
        int y = AutoScrollPosition.Y;
        foreach (var line in _lines) { line.Location = new Point(0, y); line.Join.Visible = line != _lines[0]; y += 28; }
        _add.Location = new Point(118, y + 2);
    }
}
