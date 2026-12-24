using System;
using XrayUI.Helpers;
using XrayUI.Models;

namespace XrayUI.Views;

public sealed partial class PingMethodPicker : UserControl
{
    public static readonly DependencyProperty MethodProperty = DependencyProperty.Register(
        nameof(Method), typeof(string), typeof(PingMethodPicker), new PropertyMetadata("real", OnMethodChanged));
    public string Method
    {
        get => (string)GetValue(MethodProperty);
        set => SetValue(MethodProperty, ProbeMethods.Normalize(value));
    }

    private bool syncing;
    public PingMethodPicker()
    {
        InitializeComponent();
        foreach (string mode in ProbeMethods.All)
            MethodBox.Items.Add(Loc.GetString("PingMethod_Name_" + mode));
        ShowSelection();
    }

    private static void OnMethodChanged(DependencyObject source, DependencyPropertyChangedEventArgs e)
        => ((PingMethodPicker)source).ShowSelection();

    private void ShowSelection()
    {
        if (MethodBox == null || MethodBox.Items.Count != ProbeMethods.All.Length) return;
        syncing = true;
        try
        {
            string normalized = ProbeMethods.Normalize(Method);
            MethodBox.SelectedIndex = Array.IndexOf(ProbeMethods.All, normalized);
            MethodHelp.Text = Loc.GetString("PingMethod_Help_" + normalized);
        }
        finally { syncing = false; }
    }

    private void Method_Changed(object sender, SelectionChangedEventArgs args)
    {
        int i = MethodBox.SelectedIndex;
        if (!syncing && i >= 0 && i < ProbeMethods.All.Length) Method = ProbeMethods.All[i];
    }

#if ZLV_SMOKE_TEST
    internal bool ExercisePicker()
    {
        if (MethodBox.Items.Count != 4) return false;
        for (int i = 0; i < 4; i++)
        {
            MethodBox.SelectedIndex = i;
            if (Method != ProbeMethods.All[i] || string.IsNullOrWhiteSpace(MethodHelp.Text)) return false;
        }
        MethodBox.SelectedIndex = 0;
        return Method == "real";
    }
#endif
}
