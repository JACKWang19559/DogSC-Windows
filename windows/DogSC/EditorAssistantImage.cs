using DogSC.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics.Imaging;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;
using WinRT.Interop;

namespace DogSC;

public sealed partial class EditorView
{
    private byte[]? _assistantImage;
    private readonly TextBlock _draftSummary = Hint("",Blue);
    private readonly Grid _attachmentRow = Columns(-1,0);

    private void BuildAttachmentRow(StackPanel body)
    {
        Place(_attachmentRow, _draftSummary);
        Place(_attachmentRow, Tool(Symbol.Cancel, "删除截图或退出翻译模式", () =>
        {
            if (_assistantImage != null) _assistantImage = null;
            else SetAssistantDraft("",false);
            UpdateSendButton();
        }), column:1);
        body.Children.Add(_attachmentRow);
        // TextBox may skip its Paste event if the clipboard contains no text.
        _assistantInstruction.PreviewKeyDown += async (_, args) =>
        {
            if (args.Key != Windows.System.VirtualKey.V ||
                (Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Control)
                    & Windows.UI.Core.CoreVirtualKeyStates.Down) == 0) return;
            await PasteBitmapAsync(() => args.Handled = true);
        };
        _assistantInstruction.Paste += async (_, args) => await PasteBitmapAsync(() => args.Handled = true);
        async Task PasteBitmapAsync(Action handled)
        {
            try
            {
                var content = Clipboard.GetContent();
                if (!content.Contains(StandardDataFormats.Bitmap) || content.Contains(StandardDataFormats.Text)) return;
                handled();
                var image = await content.GetBitmapAsync();
                using var stream = await image.OpenReadAsync();
                await AddAssistantImageAsync(stream);
            }
            catch (Exception) { if (!_disposed) Status("无法读取剪贴板中的截图，请用 ＋ 选择图片。", true); }
        }
    }

    private void UpdateAttachmentRow()
    {
        _attachmentRow.Visibility = _assistantImage == null && !_translationOnly ? Visibility.Collapsed : Visibility.Visible;
        _draftSummary.Text = _assistantImage == null ? "仅翻译字幕 · 输入目标语言" :
            ActiveAssistant?.Provider != AssistantProvider.Codex ? "已添加截图，请切换至 Codex" :
            $"将随要求发送 1 张截图 · {Math.Max(1,_assistantImage.Length / 1024)} KB";
    }

    private async void PickAssistantImage()
    {
        if (_disposed || IsBusy) return;
        try
        {
            var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.PicturesLibrary };
            foreach (var ext in new[] { ".jpg", ".jpeg", ".png", ".bmp" }) picker.FileTypeFilter.Add(ext);
            InitializeWithWindow.Initialize(picker,_hwnd);
            var file = await picker.PickSingleFileAsync();
            if (file == null || _disposed) return;
            using var stream = await file.OpenReadAsync();
            await AddAssistantImageAsync(stream);
        }
        catch (Exception) { if (!_disposed) Status("无法读取图片，请换一张截图。",true); }
    }

    private async Task AddAssistantImageAsync(IRandomAccessStream stream)
    {
        if (stream.Size > 64UL * 1024 * 1024) { Status("图片过大，请裁剪后重试。", true); return; }
        var decoder = await BitmapDecoder.CreateAsync(stream);
        if (decoder.PixelWidth * (ulong)decoder.PixelHeight > 48_000_000)
        { Status("图片尺寸过大，请裁剪后重试。", true); return; }
        var scale = Math.Min(1d,2048d / Math.Max(decoder.PixelWidth,decoder.PixelHeight));
        var transform = new BitmapTransform { ScaledWidth = Math.Max(1,(uint)(decoder.PixelWidth * scale)),
            ScaledHeight = Math.Max(1,(uint)(decoder.PixelHeight * scale)) };
        using var bitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
            transform, ExifOrientationMode.RespectExifOrientation, ColorManagementMode.ColorManageToSRgb);
        using var clean = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, clean);
        encoder.SetSoftwareBitmap(bitmap);
        await encoder.FlushAsync();
        if (clean.Size > 16UL * 1024 * 1024) { Status("请使用小于 16 MiB 的截图。", true); return; }
        using var reader = new DataReader(clean.GetInputStreamAt(0));
        var bytes = new byte[await reader.LoadAsync((uint)clean.Size)];
        reader.ReadBytes(bytes);
        if (_disposed || IsBusy) return;
        _assistantImage = bytes;
        UpdateSendButton();
        _assistantInstruction.Focus(FocusState.Programmatic);
    }
}
