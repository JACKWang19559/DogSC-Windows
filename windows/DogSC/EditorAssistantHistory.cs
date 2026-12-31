using DogSC.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System.Diagnostics;

namespace DogSC;

public sealed partial class EditorView
{
    // Keep the text only in the current editor. In particular, do not retain image attachments
    // or keep old snapshots alive just to populate the history menu.
    private sealed record AssistantTurn(string Prompt, string Result, bool Translation);
    private readonly List<AssistantTurn> _assistantHistory = [];
    private readonly TextBlock _thread = Label("新对话",13,Ink,true);
    private readonly Button _newThread = Tool(Symbol.Add, "新对话");
    private AssistantTurn? _currentTurn;

    private FrameworkElement AssistantHeader()
    {
        var head = Pair(Label("助手",15,Ink,true),Tool(Symbol.DockLeft,"收起助手",()=> ShowSide(Studio.None)));
        head.Height = 47;
        head.Margin = new Thickness(14,0,8,0);
        var tools = Row(1);
        var history = Tool(Symbol.Clock,"对话记录");
        history.Click += (_,_) =>
        {
            var menu = new MenuFlyout();
            if (_assistantHistory.Count == 0)
                menu.Items.Add(new MenuFlyoutItem { Text = "本次编辑还没有对话", IsEnabled = false });
            foreach (var item in _assistantHistory)
            {
                var entry = new MenuFlyoutItem { Text = TurnTitle(item) };
                entry.Click += (_,_) =>
                {
                    if (IsBusy || _disposed) return;
                    if (_currentTurn == item && _proposal != null)
                    { ShowAssistantPage(_assistantReviewScroll); return; }
                    if (_proposal != null) { Status("请先应用或放弃当前建议。"); return; }
                    _directProvider = null;
                    _currentTurn = item;
                    _thread.Text = TurnTitle(item);
                    ClearProposal(item.Prompt + "\n\n" + item.Result);
                    SetAssistantDraft(item.Prompt,item.Translation);
                };
                menu.Items.Add(entry);
            }
            menu.ShowAt(history);
        };
        _newThread.Click += (_,_) => ResetAssistantThread();
        _newThread.IsEnabled = false;
        var more = Tool(Symbol.More,"助手更多选项");
        more.Click += (_,_) =>
        {
            var menu = new MenuFlyout();
            void Add(string title, Action action)
            {
                var item = new MenuFlyoutItem { Text = title };
                item.Click += (_,_) => action();
                menu.Items.Add(item);
            }
            Add("打开 AI 工作区", () =>
            {
                try
                {
                    var dir = Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(_project.ProjectFile)!, "AI 工作区"));
                    Process.Start(new ProcessStartInfo(dir.FullName) { UseShellExecute = true });
                }
                catch { Status("无法打开当前工程的 AI 工作区。",true); }
            });
            Add("复制接入说明", () =>
            {
                try { CopyConnectionInstructions(true); Status("已复制 DogSC 接入说明。"); }
                catch (Exception ex) { Status(ex.Message,true); }
            });
            menu.Items.Add(new MenuFlyoutSeparator());
            if (_currentTurn != null)
                Add("清空当前对话", () => { if (_currentTurn is { } turn) _assistantHistory.Remove(turn); ResetAssistantThread(); });
            Add("AI 助手设置…", OpenAssistantSettings);
            menu.ShowAt(more);
        };
        tools.Children.Add(history);
        tools.Children.Add(_newThread);
        tools.Children.Add(more);
        _thread.TextTrimming = TextTrimming.CharacterEllipsis;
        var thread = Pair(_thread, tools);
        thread.Height = 40;
        thread.Margin = new Thickness(14,0,8,0);
        return new StackPanel { Children = { head, Line(), thread } };
    }

    private static string TurnTitle(AssistantTurn turn)
    {
        var value = (turn.Translation ? "翻译为" : "") + turn.Prompt.ReplaceLineEndings(" ");
        return value.Length > 25 ? value[..25] + "…" : value;
    }

    private void SaveAssistantTurn(string text, AssistantPlan plan, bool translate)
    {
        _currentTurn = new AssistantTurn(text, plan.Describe(), translate);
        _assistantHistory.Insert(0,_currentTurn);
        if (_assistantHistory.Count > 20) _assistantHistory.RemoveAt(_assistantHistory.Count - 1);
        _thread.Text = TurnTitle(_currentTurn);
        _newThread.IsEnabled = true;
    }

    private void ResetAssistantThread()
    {
        if (IsBusy || _disposed) return;
        _directProvider = null;
        _currentTurn = null;
        _thread.Text = "新对话";
        _newThread.IsEnabled = false;
        _assistantImage = null;
        ClearProposal("");
        ShowAssistantPage(_aiScroll);
        SetAssistantDraft("",false);
    }
}
