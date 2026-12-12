# 点一次「开始解密」，程序做了什么？

打开[完整的 C# 源码](PdfBatchUnlock.cs)，用 Ctrl+F 搜索下面的方法名。第一遍先跟着一份文件走完流程。第二遍再看第 6、7 节里 C# 怎样和 PDFium 交换数据。文中的行号对应这个版本，部分片段为了教学省略了界面样式和错误处理。

## 先猜一次运行结果

假设列表从上到下有三份文件。第一份是密码正确的加密文档，第二份用了另一个密码，第三份是普通 PDF。输出目录里已经有一个同名的「第一讲.pdf」。

| 当前文件 | 这轮发生了什么 | 成功 / 跳过 / 失败 | 进度 |
| --- | --- | --- | --- |
| 还没开始 | 三个计数器都是 0 | 0 / 0 / 0 | 0 / 3 |
| 第一讲.pdf | 保存成「第一讲 (2).pdf」 | 1 / 0 / 0 | 1 / 3 |
| 第二讲.pdf | 显示「密码不正确」 | 1 / 0 / 1 | 2 / 3 |
| 复习提纲.pdf | 发现没有加密，跳过 | 1 / 1 / 1 | 3 / 3 |

为什么只有一份成功，进度条却走满了？带着这个问题看第 4 节。

```mermaid
flowchart TD
    A["Main 创建窗口"] --> B["AddPaths 把文件加入列表"]
    B --> C["用户点击开始，触发 RunBatch"]
    C --> D{"还有文件吗？"}
    D -->|有| E["Pdf.Export 处理一份"]
    E -->|返回新路径| F["成功数加一"]
    E -->|返回 null| G["跳过数加一"]
    E -->|抛出异常| H["失败数加一"]
    F --> I["进度加一"]
    G --> I
    H --> I
    I --> D
    D -->|没有| J["显示统计，恢复按钮"]
```

## 1. 从文件末尾的 Main 开始读

[第 408 行附近](PdfBatchUnlock.cs#L408) · 先找到程序入口。

```csharp
var window = new MainWindow();
if (args.Length > 0) window.AddPaths(args);
Application.Run(window);
```

- `Main` 是启动时调用的方法。一个方法就是一段有名字、可以被调用的代码。
- `new MainWindow()` 创建一个窗口对象。创建时会自动执行同名的构造方法，按钮和输入框就在那时创建。
- `var` 表示让编译器从右边推断变量类型。这里等价于写 `MainWindow window = new MainWindow();`。
- `args` 是启动程序时收到的一组字符串。如果把文件拖到 EXE 图标上启动，文件路径就可以从这里进入。
- `Application.Run(window)` 让窗口接收鼠标、键盘等消息。窗口关闭后，这一行才结束。

完整代码还会在创建窗口前初始化 PDFium，并在退出时用 `finally` 释放它。源码有两个主要的类，`MainWindow` 管界面和队列，`Pdf` 管单份文档的读写。类可以先理解成一组相关数据和方法的集合。

## 2. 按钮怎么知道该调用哪个方法？

[第 176 行](PdfBatchUnlock.cs#L176) 和 [第 255 行](PdfBatchUnlock.cs#L255) 要放在一起看。

```csharp
run = MakeButton("开始解密", 577, 475, 157, RunBatch);
```

前三个数字分别表示横坐标、纵坐标和宽度。最后传入的 `RunBatch` 是方法本身。进入 `MakeButton` 后，参数名变成了 `click`。

```csharp
button.Click += click;
```

这里的 `+=` 表示给点击事件登记一个处理方法。程序启动时先登记，等用户点击才执行。可以把它读成「这个按钮被点击时，请调用 RunBatch」。

同样的写法还出现在「显示密码」复选框中。勾选状态改变时，`!reveal.Checked` 会把真假翻转。勾选为真，`UseSystemPasswordChar` 就变为假，输入框显示实际字符。

**动手试试**　把第 255 行的「开始解密」改成「生成副本」，重新构建。文字会变化，点击行为仍由最后那个参数决定。

## 3. 拖进来的文件怎样变成列表？

[第 302 行的 AddPaths](PdfBatchUnlock.cs#L302) 同时接收拖放、选择文件和选择文件夹的结果。

```csharp
var entries = Directory.Exists(path) ? Directory.GetFiles(path, "*.pdf") : new[] { path };
```

`条件 ? A : B` 表示条件成立就选 A，否则选 B。刚开始可以把它展开成更熟悉的写法。

```csharp
string[] entries;
if (Directory.Exists(path))
    entries = Directory.GetFiles(path, "*.pdf");
else
    entries = new[] { path };
```

两条路都会得到一个路径数组，所以后面只要写一套 `foreach` 循环。程序先把列表中已有的完整路径放进 `HashSet<string>`。这个集合只保留一份相同的值。

```csharp
if (!seen.Add(full)) continue;  // 从原来的复合条件中单独取出这一项
```

第一次添加路径，`Add` 返回真，前面的 `!` 变成假，继续创建列表行。再拖一次相同路径，`Add` 返回假，`continue` 就会跳到下一轮。这里使用忽略大小写的比较。

列表只显示文件名，完整路径藏在这一行的 `Tag` 属性里。因此两个文件夹中的「第一讲.pdf」可以同时加入。`RefreshList` 按第一行所在目录设置默认输出位置。手动换过位置后，`customFolder` 会记住这个选择。

## 4. RunBatch 怎样处理一批文件？

[第 348 行](PdfBatchUnlock.cs#L348) · 这是最值得先读懂的方法。

```csharp
if (busy) return;
string key = password.Text;
string destination = folder.Text;
password.Clear();
```

`busy` 用来避免重复启动。完整方法还会检查列表和密码是否为空。先把输入框里的值保存在局部变量 `key`，再清空输入框，所以循环中仍然可以使用这次输入的密码。清空输入框不等于立即清除内存中的所有字符串副本。

下面保留循环的核心结构，省略颜色、提示文字等界面代码。

```csharp
foreach (ListViewItem row in files.Items)
{
    string path = (string)row.Tag;
    try
    {
        string result = await Task.Run(() => Pdf.Export(path, destination, key));
        if (result == null) skipped++;
        else success++;
    }
    catch (Exception ex)
    {
        failed++;
        row.SubItems[1].Text = ex.Message;
    }
    progress.Value++;
}
```

- `(string)row.Tag` 把先前保存的对象当作字符串取出。第一轮拿到「第一讲.pdf」的完整路径。
- `() => Pdf.Export(...)` 是一小段待执行的代码。`()` 表示它不需要额外参数，右侧直接使用已有的路径、目录和密码。
- `Task.Run` 让后台线程做文件工作。`await` 暂停本轮方法，窗口仍能处理重绘等消息。等结果回来才进入下一轮，所以文件按顺序处理。
- `try` 内发生异常时，程序跳到这一轮的 `catch`。第二讲密码错误，失败数加一，循环仍能处理第三份。
- `progress.Value++` 在成功、跳过和捕获异常之后都会执行。它统计已经处理过的文件数，因此示例结果是 3/3。

外面还有一层 `finally`，负责把 `busy` 改回假并恢复按钮。可以把这三种语句记成「尝试执行」「出错怎么办」「退出前做什么」。

## 5. Pdf.Export 怎样保证原件还在？

[第 100 行](PdfBatchUnlock.cs#L100) · 现在把注意力缩小到一份文件。

```csharp
internal static string Export(string input, string folder, string password)
```

从右往左读参数，密码、输出目录和输入路径都是字符串。方法名左边的 `string` 表示正常返回的是字符串类型。调用时写 `Pdf.Export(...)`，因为 `static` 允许直接通过类名调用。

| 代码走到哪里 | 交给 RunBatch 的结果 |
| --- | --- |
| 文件已加密，成功保存 | `return target;`，返回副本完整路径 |
| 原文件没有加密 | 读取操作先返回 0，随后 `Export` 返回 `null`，表示无需生成副本 |
| 密码错误、加密文档有签名、无法写入等 | `throw` 抛出异常，交给这一行的 `catch` |

原文件用只读方式打开。新内容先写入输出目录里的随机临时文件，完成后再检查。

```csharp
bool valid = Read(temp, "", doc => FPDF_GetSecurityHandlerRevision(doc) < 0 &&
    FPDF_GetPageCount(doc) == pages);
```

传入空密码试着打开副本。`&&` 表示两个条件都要成立，即副本没有加密、页数和原件相等。打不开时会抛出异常，检查不通过也会报错。这两个条件不能证明每个字、每个表单都相同。

通过检查才执行 `File.Move(temp, target)`。如果已有「第一讲.pdf」，程序尝试「第一讲 (2).pdf」。如果是其他写入错误，就继续报告错误。成功后把 `temp` 设为 `null`，失败时由 `finally` 尝试删除尚未交付的临时文件。

## 6. Read<T> 为什么能返回两种类型？

[第 39 行](PdfBatchUnlock.cs#L39) · 这一节可以第二遍再读。

```csharp
private static T Read<T>(string path, string password, Func<IntPtr, T> action)
```

两次读取都需要打开文件、检查密码、用完关闭。中间要做的事不同，所以代码把「打开后做什么」当成参数 `action` 传进来。`T` 是返回类型的占位符，编译器可以根据传入的方法推断它。

| 使用位置 | action 做什么 | T 是什么 |
| --- | --- | --- |
| 第一次读取原件 | 写副本并返回页数 | `int`，例如 28 |
| 第二次读取副本 | 判断加密状态和页数是否正确 | `bool`，即真或假 |

`IntPtr` 在这里代表 PDFium 交给程序的文档句柄，可以把它想成一张临时取件号。`Func<IntPtr, T>` 表示一个接收句柄、返回 T 的方法。真正调用它的地方只有这一句。

```csharp
try { return action(doc); }
finally { FPDF_CloseDocument(doc); }
```

即使写了 `return`，离开方法前也会执行 `finally`。文档一旦关闭，那个句柄就不能再用。

再看几个底层细节。开头的 `using System.IO;` 让代码可以直接写 `File`。方法里的 `using (var stream = ...)` 则负责在离开代码块时释放资源。内存映射让 PDFium 能通过内存地址读取文件，所以文档关闭前必须保留映射。密码会编码为 UTF-8 字节，末尾的 `\0` 表示字符串结束。PDFium 返回空句柄时，代码通过错误码判断是否密码错误。

## 7. WriteCopy 里的数据从哪里来？

[第 15 行的声明](PdfBatchUnlock.cs#L15) 和 [第 68 行的写入逻辑](PdfBatchUnlock.cs#L68) 配合使用。

```csharp
int saved = FPDF_SaveAsCopy(doc, ref writer, RemoveSecurity);
```

`[DllImport]` 和 `extern` 告诉 C# 去 `pdfium.dll` 找具体实现。PDFium 用提供的密码打开文档，保存时由 `RemoveSecurity` 指定生成免密码副本。C# 负责组织界面、文件和错误处理。程序没有遍历或猜测密码的循环。

`writer` 中有一个写入方法。C# 先把它交给 PDFium，等 PDFium 有数据要输出时，再反过来调用这个方法。这叫**回调**，和第 2 节先登记点击事件、稍后再执行有相似之处。

```csharp
int count = (int)Math.Min(size, (uint)buffer.Length);
Marshal.Copy(source, buffer, 0, count);
output.Write(buffer, 0, count);
source = IntPtr.Add(source, count);
size -= (uint)count;
```

假设一次拿到 70,000 字节，缓冲区只能装 65,536 字节。第一轮写入 65,536 字节，读取位置向前移动，剩下 4,464 字节。第二轮只写 4,464 字节。此时 `size` 为 0，循环结束。若每次都写满整个缓冲区，最后一次就可能把上一轮残留的数据也写进去。

## 8. 三道小练习

1. 在 [RefreshList](PdfBatchUnlock.cs#L337) 把默认目录名改成「复习资料」，重新构建，添加一份文件。观察输出位置什么时候更新。
2. 在纸上把 `try/catch` 挪到整个 `foreach` 外面。第二份文件抛出异常时，第三份还会处理吗？
3. 如果要在每行显示原件页数，最先要解决什么问题？回看 `Export` 和 `RunBatch` 之间传递了什么。

<details>
<summary>点开核对答案</summary>

1. 添加或移除文件会调用 `RefreshList`。如果手动选择过输出位置，`customFolder` 会阻止自动改写。清空列表后再添加可以恢复默认选择。
2. 第三份不会处理。异常会直接跳到循环外的 `catch`，程序不会自动回到下一轮。
3. 页数目前只保存在 `Export` 内部，界面收到的只有路径或 `null`。可以设计一个包含路径和页数的结果类，让 `Export` 返回这个对象，再由界面读取它的页数。要同时考虑跳过和失败时这一列显示什么。

</details>

[返回项目首页](README.md)
