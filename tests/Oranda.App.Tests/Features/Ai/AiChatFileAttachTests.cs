using System.Text;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Oranda.App.Features.Ai.Chat;
using Oranda.App.Features.Localization;
using Oranda.App.Tests.Shell.Headless;
using Oranda.Core.Ai.Contracts;

namespace Oranda.App.Tests.Features.Ai;

/// <summary>
/// 대화 파일 첨부(사용자 요청 2026-12-11: 「파일도 드래그 또는 붙여넣기로 첨부 할 수 있도록 하자.」): 형식·크기 판정, 글자 판별(UTF-8·BOM·CP949),
/// 대화 모델의 개수·합계 한도와 보내기·되돌리기, 붙여 넣기·끌어 놓기·파일 선택의 이미지/파일 나누기.
/// </summary>
public class AiChatFileAttachTests
{
    static AiChatFileAttachTests() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    // ---- 판정 ----

    [Theory]
    [InlineData("query.sql")]
    [InlineData("pkg_body.pkb")]
    [InlineData("notes.txt")]
    [InlineData("data.csv")]
    [InlineData("config.yaml")]
    [InlineData("Main.java")]
    public void Known_text_extensions_are_read_as_text(string name)
    {
        var result = AiFileReader.Read(name, "/example/" + name, Encoding.UTF8.GetBytes("SELECT 1 FROM dual"));

        var file = Assert.IsType<ChatFile>(result.File);
        Assert.Equal(AiFileKind.Text, file.Attachment.Kind);
        Assert.Equal("SELECT 1 FROM dual", file.Attachment.Text);
        Assert.Equal("/example/" + name, file.FullPath);
    }

    [Fact]
    public void Invalid_utf8_falls_back_to_cp949_and_a_bom_is_honoured()
    {
        var cp949 = Encoding.GetEncoding(949).GetBytes("-- 사원 조회\nSELECT ename FROM emp");
        Assert.Equal("-- 사원 조회\nSELECT ename FROM emp", AiFileReader.Read("legacy.sql", null, cp949).File!.Attachment.Text);

        var bom = new byte[] { 0xEF, 0xBB, 0xBF }.Concat(Encoding.UTF8.GetBytes("한글")).ToArray();
        Assert.Equal("한글", AiFileReader.Read("bom.txt", null, bom).File!.Attachment.Text);

        var utf16 = Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes("부서")).ToArray();
        Assert.Equal("부서", AiFileReader.Read("wide.unknownext", null, utf16).File!.Attachment.Text); // UTF-16 BOM 이면 NUL 이 있어도 글
    }

    [Fact]
    public void Unknown_extensions_are_sniffed_for_nul_bytes()
    {
        Assert.NotNull(AiFileReader.Read("Makefile", null, Encoding.UTF8.GetBytes("all:\n\techo ok")).File);
        var binary = AiFileReader.Read("blob.dat", null, [0x01, 0x00, 0x02, 0x03]);
        Assert.Null(binary.File);
        Assert.Equal(AiFileText.F(AiFileText.UnsupportedType, "blob.dat"), binary.Error);
    }

    [Theory]
    [InlineData("report.xlsx")]
    [InlineData("memo.docx")]
    [InlineData("bundle.zip")]
    [InlineData("setup.exe")]
    public void Office_archive_and_executable_files_are_rejected_by_name(string name)
    {
        var result = AiFileReader.Read(name, null, Encoding.UTF8.GetBytes("looks like text"));

        Assert.Null(result.File);
        Assert.Contains("(지원: SQL·텍스트·CSV·JSON·XML·PDF)", result.Error, StringComparison.Ordinal);
        Assert.StartsWith("지원하지 않는 파일 형식입니다: " + name, result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Sizes_are_limited_per_kind_and_empty_files_are_skipped()
    {
        var big = AiFileReader.Read("huge.sql", null, Encoding.UTF8.GetBytes("x"), size: AiFileReader.MaxTextBytes + 1);
        Assert.Null(big.File);
        Assert.Contains("글 파일은 1 MB 까지", big.Error, StringComparison.Ordinal);
        Assert.NotNull(AiFileReader.PreCheck("huge.sql", AiFileReader.MaxTextBytes + 1)); // 읽기 전에 거른다

        var pdf = "%PDF-1.4\n"u8.ToArray();
        Assert.Equal(AiFileKind.Pdf, AiFileReader.Read("spec.pdf", null, pdf).File!.Attachment.Kind);
        Assert.Contains("PDF 는 20 MB 까지", AiFileReader.Read("spec.pdf", null, pdf, size: AiFileReader.MaxPdfBytes + 1).Error, StringComparison.Ordinal);
        Assert.Null(AiFileReader.Read("fake.pdf", null, Encoding.UTF8.GetBytes("not a pdf")).File); // 이름만 PDF

        Assert.Equal(AiFileText.F(AiFileText.EmptyFile, "empty.sql"), AiFileReader.Read("empty.sql", null, []).Error);
    }

    [Fact]
    public async Task Reading_a_stream_checks_the_size_before_reading()
    {
        var opened = false;
        var skipped = await AiFileSources.ReadOneAsync("huge.sql", null, AiFileReader.MaxTextBytes + 10, () =>
        {
            opened = true;
            return Task.FromResult<Stream>(new MemoryStream());
        });
        Assert.False(opened);
        Assert.Null(skipped.File);

        var read = await AiFileSources.ReadOneAsync("query.sql", "/example/query.sql", null, () => Task.FromResult<Stream>(new MemoryStream(Encoding.UTF8.GetBytes("SELECT 2"))));
        Assert.Equal("SELECT 2", read.File!.Attachment.Text);

        var failed = await AiFileSources.ReadOneAsync("locked.sql", null, null, () => throw new IOException("locked"));
        Assert.Equal(AiFileText.F(AiFileText.Unreadable, "locked.sql"), failed.Error);
    }

    [Fact]
    public void The_inline_section_fences_content_longer_than_inner_backticks()
    {
        var text = "before\n```sql\nSELECT 1\n```\nafter";
        var section = AiFileReader.InlineSection([new AiFileAttachment("notes.md", AiFileKind.Text, text.Length, Text: text), new AiFileAttachment("spec.pdf", AiFileKind.Pdf, 9, Data: [1])]);

        Assert.StartsWith("[첨부 파일]\n", section, StringComparison.Ordinal);
        Assert.Contains("- spec.pdf (", section, StringComparison.Ordinal);
        Assert.Contains("파일: notes.md (", section, StringComparison.Ordinal);
        Assert.Contains("````\n" + text + "\n````", section, StringComparison.Ordinal);
        Assert.Equal(string.Empty, AiFileReader.InlineSection([]));
    }

    // ---- 대화 모델 ----

    private static AiFileReadResult Ok(string name, long size = 10) =>
        new(new ChatFile(new AiFileAttachment(name, AiFileKind.Text, size, Text: "x"), "/example/" + name), null);

    [Fact]
    public void Files_are_limited_to_five_and_two_megabytes_of_text_with_notices()
    {
        var vm = new AiChatViewModel();

        Assert.Equal(5, vm.AddFiles(Enumerable.Range(1, 7).Select(i => Ok($"f{i}.sql"))));
        Assert.Equal(5, vm.FileAttachments.Count);
        Assert.Equal(AiFileText.F(AiFileText.TooMany, 5), vm.AttachNotice);
        Assert.Equal("파일 5개 · 최대 5개", vm.FooterText);

        vm.FileAttachments.Clear();
        vm.AddFiles([Ok("a.sql", AiFileReader.MaxTextBytes), Ok("b.sql", AiFileReader.MaxTextBytes), Ok("c.sql", 1)]);
        Assert.Equal(["a.sql", "b.sql"], vm.FileAttachments.Select(f => f.Name));
        Assert.Equal(AiFileText.F(AiFileText.TotalTooLarge, "c.sql"), vm.AttachNotice);

        vm.AddFiles([new AiFileReadResult(null, "거절 까닭")]);
        Assert.Equal("거절 까닭", vm.AttachNotice);
    }

    [Fact]
    public void Files_alone_enable_send_and_ride_on_the_follow_up_and_can_be_restored()
    {
        var vm = new AiChatViewModel();
        ChatFollowUp? sent = null;
        vm.FollowUpRequested += (_, f) => sent = f;
        Assert.False(vm.SendCommand.CanExecute(null));

        vm.AddFiles([Ok("query.sql")]);
        Assert.True(vm.SendCommand.CanExecute(null));
        vm.SendCommand.Execute(null);

        Assert.NotNull(sent);
        Assert.Equal("query.sql", Assert.Single(sent!.Files).Name);
        Assert.Empty(vm.FileAttachments);

        vm.RestoreFollowUp(sent);
        Assert.Equal("query.sql", Assert.Single(vm.FileAttachments).Name);

        vm.RemoveFileCommand.Execute(vm.FileAttachments[0]);
        Assert.Empty(vm.FileAttachments);
    }

    [Fact]
    public void Files_can_be_picked_even_when_the_model_takes_no_images()
    {
        var vm = new AiChatViewModel { SettingsProvider = () => AiChatImageAttachTests.ProfileSettings(supportsImages: false) };
        vm.RefreshActiveModel();

        Assert.False(vm.CanAttach);
        Assert.True(vm.CanPick);
    }

    [Fact]
    public void Every_file_text_has_an_english_entry()
    {
        string[] texts =
        [
            .. AiFileText.All, "(파일)", "보낸 파일", "붙인 파일", "파일 빼기", "이미지·파일 첨부", "이미지·SQL·텍스트·PDF", "모든 파일",
            "입력한 글과 붙인 파일은 가려지지 않습니다", "AI 에게 묻거나 요청하세요. 이미지·파일은 붙여 넣거나 끌어 놓으세요.",
        ];
        foreach (var text in texts)
        {
            Assert.True(LiteralTranslator.Table.ContainsKey(text), "literals-en 없음: " + text);
        }
    }

    // ---- 입구: 붙여 넣기·끌어 놓기·파일 선택 ----

    private static async Task<(Window Window, AiChatView View, AiChatViewModel Vm)> Open()
    {
        var vm = new AiChatViewModel();
        var window = new Window { Width = 440, Height = 820, Content = new AiChatView { DataContext = vm } };
        window.Show();
        await Task.Yield();
        return (window, (AiChatView)window.Content!, vm);
    }

    private static async Task<IStorageFile> FileAsync(Window window, string dir, string name, byte[] bytes)
    {
        var path = Path.Combine(dir, name);
        await File.WriteAllBytesAsync(path, bytes);
        return (await window.StorageProvider.TryGetFileFromPathAsync(new Uri(path)))!;
    }

    private static global::Avalonia.Input.DataTransfer Transfer(params IStorageItem[] files)
    {
        var transfer = new global::Avalonia.Input.DataTransfer();
        foreach (var file in files)
        {
            var item = new global::Avalonia.Input.DataTransferItem();
            item.SetFile(file);
            transfer.Add(item);
        }

        return transfer;
    }

    [Fact]
    public Task Dropped_or_picked_files_are_split_into_images_and_files() => HeadlessHost.Run(async () =>
    {
        var (window, view, vm) = await Open();
        var dir = Path.Combine(Path.GetTempPath(), "oranda-filedrop-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var png = await FileAsync(window, dir, "plan.png", AiChatImageAttachTests.Png(80, 40));
            var sql = await FileAsync(window, dir, "query.sql", Encoding.UTF8.GetBytes("SELECT 1 FROM dual"));
            var xlsx = await FileAsync(window, dir, "report.xlsx", [0x50, 0x4B, 0x03, 0x04]);
            var transfer = Transfer(png, sql, xlsx);

            Assert.True(AiFileSources.HasFile(transfer));
            Assert.False(AiFileSources.HasFile(Transfer(png))); // 이미지 파일만이면 파일 첨부가 아니다

            await AiChatView.AttachItemsAsync(vm, transfer.TryGetFiles()!); // 끌어 놓기·파일 선택이 쓰는 같은 길
            Dispatcher.UIThread.RunJobs();

            Assert.Single(vm.Attachments);
            var file = Assert.Single(vm.FileAttachments);
            Assert.Equal("query.sql", file.Name);
            Assert.Equal(Path.Combine(dir, "query.sql"), file.FullPath);
            Assert.Contains("report.xlsx", vm.AttachNotice, StringComparison.Ordinal);
            Assert.True(view.FindControl<ItemsControl>("FileAttachmentList")!.IsVisible);
            Assert.Equal("이미지 1장 · 최대 5장 · 파일 1개 · 최대 5개", vm.FooterText);
        }
        finally
        {
            window.Close();
            Directory.Delete(dir, recursive: true);
        }
    });

    [Fact]
    public Task Ctrl_V_with_copied_files_attaches_them_instead_of_their_icon() => HeadlessHost.Run(async () =>
    {
        var (window, view, vm) = await Open();
        var dir = Path.Combine(Path.GetTempPath(), "oranda-filepaste-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var sql = await FileAsync(window, dir, "query.sql", Encoding.UTF8.GetBytes("SELECT 1 FROM dual"));
            await window.Clipboard!.SetDataAsync(Transfer(sql));
            view.FindControl<TextBox>("DraftBox")!.Focus();

            window.KeyPressQwerty(PhysicalKey.V, RawInputModifiers.Control);
            await HeadlessHost.WaitUntil(() => vm.FileAttachments.Count == 1);

            Assert.Equal("query.sql", vm.FileAttachments[0].Name);
            Assert.Empty(vm.Attachments);
            Assert.Equal(string.Empty, vm.Draft);
        }
        finally
        {
            window.Close();
            Directory.Delete(dir, recursive: true);
        }
    });
}
