using System.ComponentModel;
using System.IO.Enumeration;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Crafto.Abstractions;
using Microsoft.Win32.SafeHandles;

namespace Crafto.Agent.Tools;

/// <summary>MAF-only text file tools. These path checks are not an OS sandbox.</summary>
internal static class MafFileTools
{
    private const int OutputLimit = 20_000;
    private const int FileLimit = 1024 * 1024;
    private const int EntryLimit = 10_000;
    private const int SearchBytes = 16 * FileLimit;
    private const int DepthLimit = 64;
    private const int LineLimit = 2000;
    private const int ResultLimit = 1000;
    private const string Truncated = "\n…（结果已截断）";
    private static readonly UTF8Encoding Utf8 = new(false, true);

    public static IEnumerable<IAgentTool> Create() =>
    [
        Tool("read", "读取文件", "读取工作区内的 UTF-8 文本（最多 1 MiB），保留原始换行。", ReadAsync,
            [PathParameter(), Param("offset", "起始行号，从 1 开始，默认 1", type: "integer"),
             Param("limit", "最多返回的行数，默认且上限为 2000", type: "integer")]),
        Tool("ls", "列出目录", "列出工作区内目录的直接子项，不跟随链接。", ListAsync,
            [PathParameter(false), LimitParameter(200)]),
        Tool("find", "查找文件", "递归查找工作区内匹配 glob 的文件和目录，不跟随链接，不解析 .gitignore。", FindAsync,
            [GlobParameter("pattern", true), PathParameter(false), LimitParameter(200)]),
        Tool("grep", "搜索文本", "逐行搜索工作区内的 UTF-8 文本，不跟随链接，不解析 .gitignore。", GrepAsync,
            [Param("pattern", "正则表达式（不支持回溯特性），或要查找的文字", true), PathParameter(false, "文件或目录"),
             GlobParameter("glob", false), Param("ignoreCase", "忽略大小写，默认 false", type: "boolean"),
             Param("literal", "按字面量而不是正则搜索，默认 false", type: "boolean"), LimitParameter(100)]),
        Tool("edit", "精确编辑", "仅当 oldText 在工作区内的 UTF-8 文件恰好出现一次时替换，区分大小写、保留原始换行和 BOM。", EditAsync,
            [PathParameter(), Param("oldText", "原样匹配的非空文本（含空格和换行）", true),
             Param("newText", "替换文本；空字符串表示删除", true)], mutating: true, approval: true),
        Tool("write", "写入文件", "仅在完全访问模式中创建或覆盖工作区内的 UTF-8 文本（最多 1 MiB）；父目录必须已存在。", WriteAsync,
            [PathParameter(), Param("content", "要写入的完整文本；可为空", true)], mutating: true),
    ];

    // macOS exposes these root-owned system shortcuts even for ordinary temporary directories.
    // Map only their fixed targets; workspace-controlled links are still rejected by Scope.
    internal static string NormalizeSystemAlias(string fullPath)
    {
        if (!OperatingSystem.IsMacOS()) return fullPath;
        foreach (var alias in new[] { "/tmp", "/var", "/etc" })
        {
            if (fullPath != alias && !fullPath.StartsWith(alias + "/", StringComparison.Ordinal)) continue;
            var target = "/private" + alias;
            try
            {
                if (new DirectoryInfo(alias).ResolveLinkTarget(returnFinalTarget: false)?.FullName == target)
                    return "/private" + fullPath;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            break;
        }
        return fullPath;
    }

    internal static string ResolveExistingPath(ToolInvocation invocation, string path, CancellationToken token)
        => CreateScope(invocation, token).Resolve(path, EntryKind.File, EntryKind.Directory);

    // The runtime must use this before inspecting a mutation target for its artifact snapshot.
    public static string ResolveMutationPath(ToolInvocation invocation, string name, CancellationToken token)
    {
        if (name is not ("edit" or "write")) throw new ArgumentOutOfRangeException(nameof(name));
        CheckPermission(name, invocation.Permission, token);
        return ResolveMutationPath(CreateScope(invocation, token), invocation.Json, edit: name == "edit");
    }

    private static string ResolveMutationPath(Scope scope, JsonElement args, bool edit)
    {
        var path = scope.Resolve(GetString(args, "path"), EntryKind.File, edit ? EntryKind.File : EntryKind.Missing);
        scope.Require(Path.GetDirectoryName(path)!, EntryKind.Directory);
        return path;
    }

    // PlainWorkspace.Resolve may create a directory or fall back to the user's home.
    private static Scope CreateScope(ToolInvocation invocation, CancellationToken token)
        => new(string.IsNullOrWhiteSpace(invocation.WorkspacePath) ? PlainWorkspace.Root : invocation.WorkspacePath, token);

    private static void CheckPermission(string name, PermissionMode permission, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if ((name == "edit" && permission == PermissionMode.ReadOnly) || (name == "write" && permission != PermissionMode.FullAccess))
            throw new InvalidOperationException("当前权限不允许执行此文件工具。");
    }

    private static IAgentTool Tool(string name, string label, string description,
        Func<Scope, JsonElement, CancellationToken, Task<string>> execute, IReadOnlyList<ToolParameterInfo> parameters,
        bool mutating = false, bool approval = false)
        => new FileTool(new(name, label, description, "文件", approval, parameters) { IsMutating = mutating }, execute);

    private static ToolParameterInfo Param(string name, string description, bool required = false, string type = "string")
        => new(name, type, description, required);

    private static ToolParameterInfo PathParameter(bool required = true, string? kind = null)
        => Param("path", $"工作区内{kind ?? (required ? "文件" : "目录")}路径；相对路径以工作区为根"
            + (required ? "" : "；默认工作区根目录"), required);

    private static ToolParameterInfo LimitParameter(int fallback)
        => Param("limit", $"最多返回的条数，默认 {fallback}，上限 {ResultLimit}", type: "integer");

    private static ToolParameterInfo GlobParameter(string name, bool required)
        => Param(name, "glob：* 和 ? 匹配单个路径段内字符，** 匹配任意层目录；无斜杠时匹配文件名", required);

    private sealed class FileTool(AgentToolInfo info, Func<Scope, JsonElement, CancellationToken, Task<string>> execute) : IAgentTool
    {
        public AgentToolInfo Info => info;

        public async Task<string> ExecuteAsync(ToolInvocation invocation, CancellationToken cancellationToken)
        {
            CheckPermission(Info.Name, invocation.Permission, cancellationToken);
            return await execute(CreateScope(invocation, cancellationToken), invocation.Json, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task<string> ReadAsync(Scope scope, JsonElement args, CancellationToken token)
    {
        var path = scope.Resolve(GetString(args, "path"), EntryKind.File);
        var offset = GetInt(args, "offset", 1, int.MaxValue);
        var limit = GetInt(args, "limit", LineLimit, LineLimit);
        var input = await LoadTextAsync(scope, path, token).ConfigureAwait(false) ?? throw InvalidText();
        var output = new Output();
        var line = 1;
        for (var start = 0; start < input.Text.Length; line++)
        {
            token.ThrowIfCancellationRequested();
            var end = input.Text.AsSpan(start).IndexOfAny('\r', '\n');
            end = end < 0 ? input.Text.Length : start + end + 1;
            if (end < input.Text.Length && input.Text[end - 1] == '\r' && input.Text[end] == '\n') end++;
            if (line >= offset && (line - offset >= limit || !output.Append(input.Text.AsSpan(start, end - start))))
            {
                output.Clipped = true;
                break;
            }
            start = end;
        }
        return output.ToString();
    }

    private static Task<string> ListAsync(Scope scope, JsonElement args, CancellationToken token)
        => EntriesAsync(scope, args, token, recursive: false);

    private static Task<string> FindAsync(Scope scope, JsonElement args, CancellationToken token)
        => EntriesAsync(scope, args, token, recursive: true);

    private static Task<string> EntriesAsync(Scope scope, JsonElement args, CancellationToken token, bool recursive)
    {
        var path = scope.Resolve(GetString(args, "path", ".")!, EntryKind.Directory);
        var glob = recursive ? new Glob(GetString(args, "pattern")) : null;
        var limit = GetInt(args, "limit", 200, ResultLimit);
        var budget = new Budget();
        var output = new Output();
        var count = 0;
        foreach (var entry in Walk(scope, path, budget, token, recursive))
        {
            if (glob is not null && !glob.Matches(Relative(path, entry.Path))) continue;
            if (count++ == limit || !output.AddLine(Display(scope, entry.Path) + (entry.Kind == EntryKind.Directory ? "/" : "")))
            {
                output.Clipped = true;
                break;
            }
        }
        output.Clipped |= budget.Clipped;
        return Task.FromResult(output.GetResult(recursive ? "未找到匹配项。" : "目录为空或只有不受支持的条目。"));
    }

    private static async Task<string> GrepAsync(Scope scope, JsonElement args, CancellationToken token)
    {
        var pattern = GetString(args, "pattern");
        if (pattern.Length is 0 or > 512) throw new InvalidOperationException("pattern 长度必须为 1 到 512 字符。");
        var start = scope.Resolve(GetString(args, "path", ".")!, EntryKind.File, EntryKind.Directory);
        var globArg = GetString(args, "glob", null);
        var glob = globArg is null ? null : new Glob(globArg);
        var ignoreCase = GetBool(args, "ignoreCase");
        var comparison = ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var literal = GetBool(args, "literal");
        var regex = literal ? null : new Regex(pattern, RegexOptions.CultureInvariant | RegexOptions.NonBacktracking
            | (ignoreCase ? RegexOptions.IgnoreCase : RegexOptions.None), TimeSpan.FromMilliseconds(100));
        var limit = GetInt(args, "limit", 100, ResultLimit);
        var budget = new Budget();
        var output = new Output();
        var count = 0;
        var skipped = 0;
        var singleFile = scope.Inspect(start) == EntryKind.File;
        var baseDir = singleFile ? Path.GetDirectoryName(start)! : start;
        IEnumerable<Entry> entries = singleFile ? [new(start, EntryKind.File)] : Walk(scope, start, budget, token, true);
        foreach (var entry in entries)
        {
            token.ThrowIfCancellationRequested();
            if (entry.Kind != EntryKind.File || (glob is not null && !glob.Matches(Relative(baseDir, entry.Path)))) continue;
            var input = await LoadTextAsync(scope, entry.Path, token, budget).ConfigureAwait(false);
            if (budget.OutOfBytes) break;
            if (input is null)
            {
                if (singleFile) throw InvalidText();
                skipped++;
                continue;
            }

            using var reader = new StringReader(input.Value.Text);
            for (int line = 1; reader.ReadLine() is { } text; line++)
            {
                token.ThrowIfCancellationRequested();
                var index = MatchIndex(text, pattern, comparison, regex);
                if (index < 0) continue;
                if (count++ == limit || !output.AddLine($"{Display(scope, entry.Path)}:{line}:{Preview(text, index)}"))
                {
                    output.Clipped = true;
                    return output.ToString();
                }
            }
        }
        if (skipped != 0) output.AddLine($"（已跳过 {skipped} 个非 UTF-8 文本或超过 1 MiB 的文件）");
        output.Clipped |= budget.Clipped;
        return output.GetResult("未找到匹配的文本。");
    }

    private static int MatchIndex(string text, string pattern, StringComparison comparison, Regex? regex)
    {
        if (regex is null) return text.IndexOf(pattern, comparison);
        var matches = regex.EnumerateMatches(text);
        return matches.MoveNext() ? matches.Current.Index : -1;
    }

    private static string Preview(string text, int index)
    {
        const int width = 500;
        if (text.Length <= width) return text;
        var start = Math.Min(Math.Max(0, index - 100), text.Length - width);
        var end = start + width;
        if (char.IsLowSurrogate(text[start])) start--;
        if (end < text.Length && char.IsLowSurrogate(text[end])) end--;
        return (start == 0 ? "" : "…") + text[start..end] + (end == text.Length ? "" : "…");
    }

    private static async Task<string> EditAsync(Scope scope, JsonElement args, CancellationToken token)
    {
        var path = ResolveMutationPath(scope, args, edit: true);
        var oldText = GetString(args, "oldText");
        var newText = GetString(args, "newText");
        if (oldText.Length == 0) throw new InvalidOperationException("oldText 不能为空。");
        var input = await LoadTextAsync(scope, path, token).ConfigureAwait(false) ?? throw InvalidText();
        var index = input.Text.IndexOf(oldText, StringComparison.Ordinal);
        if (index < 0) throw new InvalidOperationException("未找到完全匹配的 oldText，文件未修改。");
        if (input.Text.IndexOf(oldText, index + 1, StringComparison.Ordinal) >= 0)
            throw new InvalidOperationException("oldText 有多个完全匹配，文件未修改。");
        if (oldText == newText) return $"内容未改变：{Display(scope, path)}";
        if (newText.Length > FileLimit) throw InvalidText();
        var text = string.Concat(input.Text.AsSpan(0, index), newText.AsSpan(), input.Text.AsSpan(index + oldText.Length));
        await SaveTextAsync(scope, path, text, input.Bom, mustExist: true, token).ConfigureAwait(false);
        return $"已编辑：{Display(scope, path)}";
    }

    private static async Task<string> WriteAsync(Scope scope, JsonElement args, CancellationToken token)
    {
        var path = ResolveMutationPath(scope, args, edit: false);
        var content = GetString(args, "content");
        await SaveTextAsync(scope, path, content, bom: false, mustExist: false, token).ConfigureAwait(false);
        return $"已写入：{Display(scope, path)}";
    }

    private static async Task<TextInput?> LoadTextAsync(Scope scope, string path, CancellationToken token, Budget? budget = null)
    {
        scope.Require(path, EntryKind.File);
        // Unix FIFOs, sockets, and devices commonly report zero length and must not be opened to read empty text.
        var length = new FileInfo(path).Length;
        if (length == 0) return new("", false);
        if (length > FileLimit) return null;
        if (budget is not null && length > budget.BytesLeft)
        {
            budget.OutOfBytes = budget.Clipped = true;
            return null;
        }
        if (budget is not null) budget.BytesLeft -= (int)length;

        token.ThrowIfCancellationRequested();
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        // One extra byte distinguishes a stable length from a file that grew between stat and read.
        var bytes = new byte[(int)length + 1];
        var count = await stream.ReadAtLeastAsync(bytes, bytes.Length, false, token).ConfigureAwait(false);
        if (count != length) throw new IOException("读取时文件大小发生了变化。");
        var bom = bytes.AsSpan(0, count).StartsWith(Encoding.UTF8.Preamble);
        try
        {
            var start = bom ? Encoding.UTF8.Preamble.Length : 0;
            var text = Utf8.GetString(bytes, start, count - start);
            return text.Contains('\0') ? null : new(text, bom);
        }
        catch (DecoderFallbackException) { return null; }
    }

    private static async Task SaveTextAsync(Scope scope, string path, string text, bool bom, bool mustExist, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var preamble = bom ? Encoding.UTF8.Preamble.Length : 0;
        if (text.Length > FileLimit || text.Contains('\0') || Utf8.GetByteCount(text) > FileLimit - preamble)
            throw InvalidText();
        var bytes = Utf8.GetBytes(text);
        var parent = Path.GetDirectoryName(path)!;
        scope.Require(parent, EntryKind.Directory);
        var kind = scope.Require(path, EntryKind.File, mustExist ? EntryKind.File : EntryKind.Missing);
        var temp = Path.Combine(parent, $".crafto-file-{Guid.NewGuid():N}.tmp");
        var created = false;
        try
        {
            var options = new FileStreamOptions
            {
                Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None, Options = FileOptions.Asynchronous,
            };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            await using (var stream = new FileStream(temp, options))
            {
                created = true;
                if (OperatingSystem.IsMacOS() && kind == EntryKind.File)
                    MacFileSecurity.RequirePrivateStage(stream.SafeFileHandle);
                if (bom) await stream.WriteAsync(Encoding.UTF8.GetPreamble(), token).ConfigureAwait(false);
                await stream.WriteAsync(bytes, token).ConfigureAwait(false);
                await stream.FlushAsync(token).ConfigureAwait(false);
                scope.Require(path, kind);
                if (OperatingSystem.IsMacOS() && kind == EntryKind.File)
                    MacFileSecurity.Copy(path, stream.SafeFileHandle);
            }

            if (!OperatingSystem.IsWindows() && !OperatingSystem.IsMacOS() && kind == EntryKind.File)
            {
                const UnixFileMode permissions = (UnixFileMode)0x1FF; // rwxrwxrwx, without setuid/setgid/sticky bits.
                File.SetUnixFileMode(temp, File.GetUnixFileMode(path) & permissions);
            }
            scope.Require(temp, EntryKind.File);
            token.ThrowIfCancellationRequested();
            // Same-directory replacement avoids partial writes and leaves other hard links alone.
            // On Windows ReplaceFile also preserves the destination ACL instead of inheriting the temp file's ACL.
            if (OperatingSystem.IsWindows() && kind == EntryKind.File) File.Replace(temp, path, null);
            else File.Move(temp, path, overwrite: kind == EntryKind.File);
            created = false;
        }
        finally
        {
            if (created)
            {
                try
                {
                    if (scope.Inspect(temp, checkCancellation: false) == EntryKind.File) File.Delete(temp);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    private static class MacFileSecurity
    {
        private const string LibSystem = "/usr/lib/libSystem.B.dylib";
        private const int WriteOnly = 0x1, NonBlock = 0x4, CloseOnExec = 0x01000000, NoFollowAny = 0x20000000;
        private const ushort TypeMask = 0xF000, Regular = 0x8000, SetId = 0xC00;
        private const int Acl = 5, AclRaw = 100, AclSize = 101, ShowCompression = 0x20;
        private const int RemoveAcl = 1; // _FILESEC_REMOVE_ACL

        public static void RequirePrivateStage(SafeFileHandle temp)
        {
            // A mode of 0600 does not suppress ACLs inherited from the parent. Do not write any
            // content before dropping them; the original's ACL is applied after staging the text.
            using var security = new FileSecurity();
            var staged = Stat(temp, security);
            const ushort OwnerReadWrite = 0x180;
            if ((staged.Mode & ~OwnerReadWrite) != Regular || staged.Flags != 0) throw CannotPreserve();
            if (security.GetAcl().Length == 0) return;
            if (filesec_set_property(security, Acl, RemoveAcl) != 0 || fchmodx_np(temp, security) != 0)
                throw NativeError();
            Stat(temp, security);
            if (security.GetAcl().Length != 0) throw CannotPreserve();
        }

        public static void Copy(string path, SafeFileHandle temp)
        {
            // Opening without truncation enforces the original file's write permissions, including its ACL.
            var fd = open(path, WriteOnly | NonBlock | CloseOnExec | NoFollowAny);
            if (fd < 0) throw NativeError();
            using var original = new SafeFileHandle(fd, ownsHandle: true);
            using var sourceSecurity = new FileSecurity();
            using var tempSecurity = new FileSecurity();
            var source = Stat(original, sourceSecurity);
            var staged = Stat(temp, tempSecurity);

            // Refuse metadata outside the transfer's scope rather than silently dropping e.g. quarantine
            // attributes, or installing an edited set-ID executable. Existing matching attributes (such as
            // system-generated provenance) need not be reapplied.
            if ((source.Mode & TypeMask) != Regular || (staged.Mode & TypeMask) != Regular
                || (source.Mode & SetId) != 0 || source.Flags != 0 || staged.Flags != 0
                || !SameExtendedAttributes(original, temp))
                throw CannotPreserve();

            var expectedAcl = sourceSecurity.GetAcl();
            // copyfile(COPYFILE_SECURITY) can report success even if setting the owner or ACL failed.
            // Apply the native filesec in one operation, including explicitly removing any inherited ACL.
            if (expectedAcl.Length == 0 && filesec_set_property(sourceSecurity, Acl, RemoveAcl) != 0)
                throw NativeError();
            if (fchmodx_np(temp, sourceSecurity) != 0) throw NativeError();

            staged = Stat(temp, tempSecurity);
            if (staged.Owner != source.Owner || staged.Group != source.Group || staged.Mode != source.Mode
                || staged.Flags != source.Flags || !expectedAcl.AsSpan().SequenceEqual(tempSecurity.GetAcl()))
                throw CannotPreserve();
        }

        private static bool SameExtendedAttributes(SafeFileHandle original, SafeFileHandle temp)
        {
            var sourceNames = ExtendedAttributeNames(original);
            if (!sourceNames.Order(StringComparer.Ordinal).SequenceEqual(ExtendedAttributeNames(temp).Order(StringComparer.Ordinal)))
                return false;
            return sourceNames.All(name => ExtendedAttribute(original, name).AsSpan().SequenceEqual(ExtendedAttribute(temp, name)));
        }

        private static string[] ExtendedAttributeNames(SafeFileHandle file)
        {
            var length = flistxattr(file, null, 0, ShowCompression);
            if (length == 0) return [];
            if (length is < 0 or > 65536) throw CannotPreserve();
            var bytes = new byte[(int)length];
            if (flistxattr(file, bytes, (nuint)bytes.Length, ShowCompression) != length || bytes[^1] != 0)
                throw CannotPreserve();
            return Utf8.GetString(bytes).Split('\0', StringSplitOptions.RemoveEmptyEntries);
        }

        private static byte[] ExtendedAttribute(SafeFileHandle file, string name)
        {
            var length = fgetxattr(file, name, null, 0, 0, ShowCompression);
            if (length is < 0 or > FileLimit) throw CannotPreserve();
            var bytes = new byte[(int)length];
            if (fgetxattr(file, name, bytes, (nuint)bytes.Length, 0, ShowCompression) != length)
                throw CannotPreserve();
            return bytes;
        }

        private static DarwinStat Stat(SafeFileHandle file, FileSecurity security)
        {
            var result = RuntimeInformation.ProcessArchitecture == Architecture.X64
                ? fstatx_inode64(file, out var stat, security)
                : fstatx_np(file, out stat, security);
            if (result != 0) throw NativeError();
            return stat;
        }

        // 64-bit Darwin struct stat, shared by arm64 and x64.
        [StructLayout(LayoutKind.Explicit, Size = 144)]
        private struct DarwinStat
        {
            [FieldOffset(4)] public ushort Mode;
            [FieldOffset(16)] public uint Owner;
            [FieldOffset(20)] public uint Group;
            [FieldOffset(116)] public uint Flags;
        }

        private sealed class FileSecurity : SafeHandleZeroOrMinusOneIsInvalid
        {
            public FileSecurity() : base(ownsHandle: true)
            {
                SetHandle(filesec_init());
                if (IsInvalid) throw CannotPreserve();
            }

            public byte[] GetAcl()
            {
                if (filesec_query_property(this, Acl, out var present) != 0) throw NativeError();
                if (present == 0) return [];
                if (filesec_get_property(this, AclRaw, out var data) != 0
                    || filesec_get_property(this, AclSize, out var length) != 0) throw NativeError();
                if (data == 0 || length is <= 0 or > 65536) throw CannotPreserve();
                var acl = new byte[(int)length];
                Marshal.Copy(data, acl, 0, acl.Length);
                return acl;
            }

            protected override bool ReleaseHandle()
            {
                filesec_free(handle);
                return true;
            }
        }

        private static IOException CannotPreserve() => new("无法保留 macOS 文件的安全元数据，文件未修改。");
        private static IOException NativeError() => new("无法保留 macOS 文件的安全元数据，文件未修改。",
            new Win32Exception(Marshal.GetLastPInvokeError()));

        [DllImport(LibSystem, SetLastError = true)]
        private static extern int open([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags);
        [DllImport(LibSystem)]
        private static extern nint filesec_init();
        [DllImport(LibSystem)]
        private static extern void filesec_free(nint security);
        [DllImport(LibSystem, SetLastError = true)]
        private static extern int filesec_query_property(FileSecurity security, int property, out int present);
        [DllImport(LibSystem, SetLastError = true)]
        private static extern int filesec_get_property(FileSecurity security, int property, out nint value);
        [DllImport(LibSystem, SetLastError = true)]
        private static extern int filesec_set_property(FileSecurity security, int property, nint value);
        [DllImport(LibSystem, SetLastError = true)]
        private static extern int fstatx_np(SafeFileHandle file, out DarwinStat stat, FileSecurity security);
        [DllImport(LibSystem, EntryPoint = "fstatx_np$INODE64", SetLastError = true)]
        private static extern int fstatx_inode64(SafeFileHandle file, out DarwinStat stat, FileSecurity security);
        [DllImport(LibSystem, SetLastError = true)]
        private static extern int fchmodx_np(SafeFileHandle file, FileSecurity security);
        [DllImport(LibSystem)]
        private static extern nint flistxattr(SafeFileHandle file, [Out] byte[]? buffer, nuint size, int options);
        [DllImport(LibSystem)]
        private static extern nint fgetxattr(SafeFileHandle file, [MarshalAs(UnmanagedType.LPUTF8Str)] string name,
            [Out] byte[]? buffer, nuint size, uint position, int options);
    }

    private static IEnumerable<Entry> Walk(Scope scope, string directory, Budget budget, CancellationToken token,
        bool recursive, int depth = 0)
    {
        if (scope.Inspect(directory) != EntryKind.Directory) yield break;
        foreach (var path in Directory.EnumerateFileSystemEntries(directory))
        {
            token.ThrowIfCancellationRequested();
            if (budget.EntriesLeft-- <= 0)
            {
                budget.Clipped = true;
                yield break;
            }
            var kind = scope.Inspect(path);
            if (kind is not (EntryKind.File or EntryKind.Directory)) continue;
            yield return new(path, kind);
            if (recursive && kind == EntryKind.Directory)
            {
                if (depth + 1 >= DepthLimit) budget.Clipped = true;
                else
                {
                    foreach (var entry in Walk(scope, path, budget, token, true, depth + 1)) yield return entry;
                    if (budget.EntriesLeft < 0) yield break;
                }
            }
        }
    }

    private sealed class Scope
    {
        private readonly string _root;
        private readonly string _prefix;
        private readonly CancellationToken _token;

        public Scope(string path, CancellationToken token)
        {
            _token = token;
            if (!Path.IsPathFullyQualified(path) || !IsOrdinaryPath(path))
                throw new InvalidOperationException("工作区必须是普通的绝对路径。");
            _root = Path.TrimEndingDirectorySeparator(NormalizeSystemAlias(Path.GetFullPath(path)));
            _prefix = Path.EndsInDirectorySeparator(_root) ? _root : _root + Path.DirectorySeparatorChar;
            Require(_root, EntryKind.Directory);
        }

        public string Resolve(string path, EntryKind required, EntryKind alternate = EntryKind.Invalid)
        {
            _token.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(path) || path.Length > 4096 || !IsOrdinaryPath(path)
                || (Path.IsPathRooted(path) && !Path.IsPathFullyQualified(path)))
                throw new InvalidOperationException("需要普通的工作区文件或目录路径。");

            var full = Path.TrimEndingDirectorySeparator(NormalizeSystemAlias(Path.GetFullPath(path, _root)));
            Require(full, required, alternate);
            return full;
        }

        public string Relative(string path) => MafFileTools.Relative(_root, path);

        public EntryKind Require(string path, EntryKind required, EntryKind alternate = EntryKind.Invalid)
        {
            var kind = Inspect(path);
            if (kind != EntryKind.Invalid && (kind == required || kind == alternate)) return kind;
            throw new InvalidOperationException(kind switch
            {
                EntryKind.Invalid => "路径不在工作区内或不是普通路径。",
                EntryKind.Link => "不允许通过符号链接或其他重解析点访问工作区路径。",
                EntryKind.Missing => "工作区文件或目录不存在。",
                _ => required == EntryKind.Directory ? "需要目录路径。" : "需要文件路径。",
            });
        }

        public EntryKind Inspect(string path, bool checkCancellation = true)
        {
            // Ordinal even on Windows: an opted-in case-sensitive directory must not authorize a different sibling.
            if ((!string.Equals(path, _root, StringComparison.Ordinal) && !path.StartsWith(_prefix, StringComparison.Ordinal))
                || !IsOrdinaryPath(path)) return EntryKind.Invalid;
            var current = Path.GetPathRoot(path)!;
            var segments = path[current.Length..].Split(Separators, StringSplitOptions.RemoveEmptyEntries);
            for (var i = -1; i < segments.Length; i++)
            {
                if (checkCancellation) _token.ThrowIfCancellationRequested();
                if (i >= 0) current = Path.Combine(current, segments[i]);
                FileAttributes attributes;
                try { attributes = File.GetAttributes(current); }
                catch (FileNotFoundException) { return EntryKind.Missing; }
                catch (DirectoryNotFoundException) { return EntryKind.Missing; }
                if ((attributes & FileAttributes.ReparsePoint) != 0) return EntryKind.Link;
                if ((attributes & FileAttributes.Device) != 0) return EntryKind.Invalid;
                if ((attributes & FileAttributes.Directory) == 0)
                    return i == segments.Length - 1 ? EntryKind.File : EntryKind.Invalid;
            }
            return EntryKind.Directory;
        }
    }

    private static readonly char[] Separators = [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar];

    private static bool IsOrdinaryPath(string path)
    {
        if (path.Contains('\0')) return false;
        if (!OperatingSystem.IsWindows()) return true;
        var windows = path.Replace('/', '\\');
        if (windows.StartsWith(@"\\?\", StringComparison.Ordinal) || windows.StartsWith(@"\\.\", StringComparison.Ordinal))
            return false;
        if (windows.Length >= 2 && char.IsAsciiLetter(windows[0]) && windows[1] == ':') windows = windows[2..];
        foreach (var part in windows.Split('\\', StringSplitOptions.RemoveEmptyEntries))
        {
            if (part is "." or "..") continue;
            if (part.EndsWith(' ') || part.EndsWith('.') || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return false;
            var dot = part.IndexOf('.');
            var stem = (dot < 0 ? part : part[..dot]).TrimEnd(' ').ToUpperInvariant();
            if (stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$"
                || (stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal))
                    && "0123456789¹²³".Contains(stem[3]))) return false;
        }
        return true;
    }

    private sealed class Glob
    {
        private readonly string[] _parts;
        private readonly bool _nameOnly;

        public Glob(string pattern)
        {
            if (pattern.Length is 0 or > 512 || pattern.Contains('\0'))
                throw new InvalidOperationException("glob 长度必须为 1 到 512 字符，且不能包含空字符。");
            pattern = pattern.Replace('\\', '/');
            _nameOnly = !pattern.Contains('/');
            _parts = pattern.Split('/');
            if (_parts.Any(part => part is "" or "." or "..")) throw new InvalidOperationException("glob 必须是相对的名称或路径模式。");
        }

        public bool Matches(string relative)
        {
            if (_nameOnly) return MatchesPart(_parts[0], relative.AsSpan((relative.LastIndexOf('/') + 1)..));
            var segments = relative.Split('/');
            var i = 0;
            var j = 0;
            var star = -1;
            var consumed = 0;
            while (i < segments.Length)
            {
                if (j < _parts.Length && _parts[j] == "**") { star = j++; consumed = i; }
                else if (j < _parts.Length && MatchesPart(_parts[j], segments[i])) { i++; j++; }
                else if (star >= 0) { j = star + 1; i = ++consumed; }
                else return false;
            }
            while (j < _parts.Length && _parts[j] == "**") j++;
            return j == _parts.Length;
        }

        private static bool MatchesPart(string pattern, ReadOnlySpan<char> value)
            => FileSystemName.MatchesSimpleExpression(pattern, value, ignoreCase: OperatingSystem.IsWindows());
    }

    private sealed class Budget
    {
        public int EntriesLeft = EntryLimit;
        public int BytesLeft = SearchBytes;
        public bool Clipped;
        public bool OutOfBytes;
    }

    private sealed class Output
    {
        private readonly StringBuilder _text = new();
        public bool Clipped;

        public bool AddLine(string line) => (_text.Length == 0 || Append("\n")) && Append(line);

        public bool Append(ReadOnlySpan<char> value)
        {
            var room = OutputLimit - Truncated.Length - _text.Length;
            if (value.Length <= room)
            {
                _text.Append(value);
                return true;
            }
            if (room > 0 && char.IsHighSurrogate(value[room - 1])) room--;
            _text.Append(value[..room]);
            Clipped = true;
            return false;
        }

        public string GetResult(string empty) => _text.Length == 0 && !Clipped ? empty : ToString();
        public override string ToString() => _text.ToString() + (Clipped ? Truncated : "");
    }

    private static string? GetString(JsonElement args, string name, string? fallback)
        => !TryGet(args, name, out var value) ? fallback
            : value.ValueKind == JsonValueKind.String ? value.GetString()
            : throw new InvalidOperationException($"参数 {name} 必须是字符串。");

    private static string GetString(JsonElement args, string name)
        => GetString(args, name, null) ?? throw new InvalidOperationException($"缺少参数 {name}。");

    private static int GetInt(JsonElement args, string name, int fallback, int max)
        => !TryGet(args, name, out var value) ? fallback
            : value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) && number > 0 && number <= max ? number
            : throw new InvalidOperationException($"参数 {name} 必须是 1 到 {max} 的整数。");

    private static bool GetBool(JsonElement args, string name)
        => TryGet(args, name, out var value) && (value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => throw new InvalidOperationException($"参数 {name} 必须是布尔值。"),
        });

    private static bool TryGet(JsonElement args, string name, out JsonElement value)
    {
        value = default;
        return args.ValueKind == JsonValueKind.Object && args.TryGetProperty(name, out value);
    }

    private static string Relative(string root, string path) => Path.GetRelativePath(root, path).Replace(Path.DirectorySeparatorChar, '/');
    private static string Display(Scope scope, string path) => scope.Relative(path).Replace("\r", "\\r").Replace("\n", "\\n").Replace("\t", "\\t");
    private static InvalidOperationException InvalidText() => new("仅支持最多 1 MiB、不含空字符的 UTF-8 文本。");
    private readonly record struct TextInput(string Text, bool Bom);
    private readonly record struct Entry(string Path, EntryKind Kind);
    private enum EntryKind { Invalid, Missing, Link, File, Directory }
}
