using System.Windows;
using System.Windows.Input;
using BACprobe.Core.Mstp;
using BACprobe.Core.Writing;

namespace BACprobe.App;

/// <summary>
/// The one MS/TP window: listens to a trunk (receive-only) and shows who is on it, how healthy it is, and the frames going by; from a
/// clean live listen it offers to join the trunk as a master, after a typed JOIN. While joined it shows that, and Leave.
/// </summary>
public partial class MstpWindow : Window, IToolWindow
{
    private readonly MstpViewModel _vm;

    public MstpWindow(MstpViewModel viewModel)
    {
        InitializeComponent();
        WindowFit.Apply(this);
        _vm = viewModel;
        DataContext = viewModel;

        viewModel.PickOpenPath = () =>
            FileDialogs.Open(this, "Open an MS/TP capture", "MS/TP capture (*.bin)|*.bin|All files (*.*)|*.*");
        viewModel.PickSavePath = suggested =>
            FileDialogs.Save(this, "Save the MS/TP capture", suggested, "MS/TP capture (*.bin)|*.bin", ".bin");
        viewModel.PickPcapPath = suggested =>
            FileDialogs.Save(this, "Export frames for Wireshark", suggested, "Packet capture (*.pcap)|*.pcap", ".pcap");
        // Follow the newest frame, unless the tech paused to read.
        viewModel.LogChanged += () =>
        {
            if (viewModel.Paused || LogGrid.Items.Count == 0) return;
            LogGrid.ScrollIntoView(LogGrid.Items[^1]);
        };
        // The title bar's close button follows the Esc rule for a hand-over: the window stays until the join has started or been refused,
        // so the tech never loses sight of a join that is still going ahead.
        Closing += (_, e) =>
        {
            if (!_vm.IsJoining) return;
            e.Cancel = true;
            _vm.Status = "Joining: the window stays open until the join has started or been refused. It takes a few seconds.";
        };
        Closed += (_, _) => viewModel.Dispose(); // stops a listen; a join (held by the main window) stays
    }

    /// <summary>
    /// A live listen (or baud detection) stops when the window closes, so Esc asks first. While the port changes hands for a join, Esc
    /// does nothing. Otherwise it closes; a join stays on (the main window holds it, and its status bar says so).
    /// </summary>
    EscapeChoice IToolWindow.OnEscape()
    {
        if (_vm.IsJoining)
        {
            _vm.Status = "Joining: Esc does nothing until the join has started or been refused. It takes a few seconds.";
            return EscapeChoice.Ignore;
        }
        return _vm.IsListening || _vm.IsDetecting
            ? EscapeToClose.AskFirst(this, "Stop listening and close?",
                "Closing stops listening to the trunk. What was heard so far is in the capture file under %LOCALAPPDATA%\\BACprobe\\mstp, " +
                "but the live view and its findings close with the window, and joining needs a fresh listen.",
                "Stop and close", "Keep listening")
            : EscapeChoice.Close;
    }

    private void NodeGrid_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (NodeGrid.SelectedItem is MstpNodeRow row) _vm.FilterToNodeCommand.Execute(row);
    }

    /// <summary>
    /// Join: the plan from this listen, the typed JOIN confirmation (Go back focused, and the answer to Esc), then the hand-over.
    /// The listen carries on under the prompt; Go back changes nothing.
    /// </summary>
    private async void OnJoin(object sender, RoutedEventArgs e)
    {
        if (_vm.PrepareJoin() is not { } c) return;
        var content = new PromptContent(
            "Join the MS/TP trunk",
            $"BACprobe will TRANSMIT on {c.Port} as master MAC {c.Plan.Mac}",
            [
                new ConfirmFact("Port", $"{c.Port} at {c.Baud} baud"),
                new ConfirmFact("BACprobe's address", $"MAC {c.Plan.Mac} (Max_Master {c.Plan.MaxMaster})"),
            ],
            MstpActive.ConfirmationText(c.Port, c.Baud, c.Plan),
            Warning: "Joining and leaving makes the token ring pause for a moment while the other masters notice. Do not do this on a trunk you cannot afford to disturb.",
            TypeToConfirm: "JOIN");
        if (PromptWindow.Show(this, content, [new PromptButton("Join the trunk"), new PromptButton("Go back", IsCancel: true)], focusIndex: 1) != 0)
        {
            _vm.Status = _vm.IsListening ? "Not joined. Nothing was sent; the listen carries on." : "Not joined. Nothing was sent.";
            return;
        }
        await _vm.HandOverAsync(c); // never throws
    }
}
