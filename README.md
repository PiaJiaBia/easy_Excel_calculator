# 列析 · Excel 列计算器

将 Excel 文件拖入窗口，选择一列或多列即可计算常用统计量，也可以按时间顺序生成滚动 VaR 列。工作簿只在本机读取，程序不运行宏，不修改源文件。

**[下载 Windows x64 程序](https://github.com/PiaJiaBia/easy_Excel_calculator/releases/download/v1.1.0/ColumnLab.exe)** · [版本说明](https://github.com/PiaJiaBia/easy_Excel_calculator/releases/tag/v1.1.0) · [查看 VaR 导出示例](docs/rolling-var.xlsx)

在 Windows 10 或 11 x64 上双击 `ColumnLab.exe` 即可运行，无需安装 Excel 或 .NET。

![滚动 VaR 计算列与统计结果](docs/overview.png)

## 从示例开始

1. 点击“统计示例”，会打开内置工作簿并选中温度和湿度两列。均值应分别是 23.5 和 51.25。温度列有效 14 项，另有 1 个空白和 1 个非数值。
2. 切换下方统计方式。可选均值、求和、中位数、最大值、最小值和计数。计数只统计有效数值。
3. 点击“打开文件”或直接把自己的工作簿拖到窗口。一次打开一份文件，可以在左上角切换工作表。支持 .xlsx、.xls、.xlsm 和常规 .xlsb。
4. 默认把首行作为列名。没有表头时取消“首行作列名”。点击列头或单元格即可选中整列，再点一次取消。按住 Shift 可连续选列。相同的列名通过 A、B、C 等字母区分。可以拖动列头分隔线调整列宽，Shift 加滚轮横向滚动。
5. 横向排列的数据可点击“行列互换”转置，再选择新列。若原表首列是标签，转置后可将它作为列名。

## 计算滚动 VaR

点击首页“VaR 示例”，或导入自己的工作簿并确认时间顺序从早到晚。每行代表一期，程序不会自动排序或补齐日历中缺少的日期。点击列头选择一列或多列同类型数据，再点“计算 VaR”。参数窗也可单独切换数据列。设置输入类型、置信度和滚动窗口后，点“计算并添加列”。

![VaR 参数设置](docs/var-options.png)

| 输入类型 | 一期损失 | 输出 |
| --- | --- | --- |
| 收益率 | 收益率取负。0.01 或 1% 表示上涨 1% | 比例，填写本金后为金额 |
| 收益率百分点 | 裸数字除以 100 后取负。1 表示上涨 1% | 比例，填写本金后为金额 |
| 价格或净值 | 1 减去本期价格与上期价格的比值。两期均须大于零 | 比例，填写本金后为金额 |
| 盈亏金额 | 盈利为正，亏损为负，取其相反数 | 原金额单位 |

使用历史模拟法。第 t 行恰好用前 N 行的单期损失，即 t−N 到 t−1，在置信度 p 处做线性分位数插值。升序排列后，从 0 开始的分位位置为 (N−1)×p。损失为正，结果保留符号。置信度输入百分数，须大于 50 且小于 100，最多四位小数。窗口最小为 2 期。这里估计的是单期风险，窗口期数代表历史样本量。

- 不使用当期或未来观测。前 N 行留空，价格或净值需要 N+1 个连续价格，因此前 N+1 行留空。历史窗口中有缺失、非数值或无效价格时，该行留空，不向更早的数据回溯。当前行本身缺失不影响基于历史数据给出的当期值。若整列均无法计算，会提示调整输入，避免生成全空列。
- 例如，内置虚构示例 B 列的前 5 条收益率为 −4%、1%、−2%、0%、3%。选 95% 和 5 期，首个结果 E7 为 3.6000%。在 Excel 中可用 `=-PERCENTILE.INC(B2:B6,1-95%)` 复核。填写本金 100000 时得到 3600。这个短窗口仅用于核对运算。
- 每个来源列在表格右侧独立生成一列，可继续统计。切换工作表时保留结果，Ctrl + Z 撤销上一次格式操作或整批新增列。计算列为计算当时的数值快照，不会随之后的格式调整重算。
- 关闭或替换工作簿前点击“导出整表”（Ctrl + Shift + S）保存当前工作表的所有值和计算列。导出到一个新的 .xlsx，保留当前方向和行对应关系，无表头时额外加一行列名。只导出当前表，公式导出缓存值，不复制宏、图表或原样式。下方“导出统计”和“保存记录”仅保存列统计摘要。

算法参考 [欧洲央行工作论文第 2.2 节](https://www.ecb.europa.eu/pub/pdf/scpwps/ecbwp075.pdf#page=11) 和 [Microsoft 的 PERCENTILE.INC 插值规则](https://support.microsoft.com/en-us/excel/functions/percentile-inc-function)。

## 调整格式

- 点击列头或行号，再点右上角“常规”菜单，可应用数值、百分比、文本、日期格式。选中行时，格式应用于所选行，统计仍覆盖所选整列。点击“取消选行”可回到列格式。行列格式交叉时，以最后一次操作为准。
- 数值、百分比及小数位按钮只改变预览的显示精度。百分比使用实际值，例如 0.25 可显示成 25.00%，均值按 0.25 算。文本或日期格式将相应单元格排除在数值统计外。常规模式可恢复自动识别。日期显示按 Excel 1900 日期系统转换普通序列数。
- Ctrl + Z 撤销上一次格式调整。切换工作表会保留每张表的格式设置，打开其他文件或关闭文件时清除。调整后的预览不会覆盖工作簿。

## 统计与结果

- 所选列分别计算，统计完整数据区域内的所有数据行，包括隐藏行和筛选掉的行。空表尾部的全空行列不计。自动识别数字文本（小数点、规范的逗号千分位、科学计数、百分比），保留零、负数。跳过空白、非数值、布尔和日期。空列计数为 0，其他统计显示“无有效数值”。
- 公式读取上次保存在文件中的计算结果。没有缓存的公式按空白处理。需要刷新时请在 Excel 中重新计算、保存、再导入。
- Ctrl + C 复制结果，单列复制数值，多列复制带标题的表格。双击一条结果可单独复制。
- Ctrl + S 将结果和有效数、空白、非数值的数量导出为新的 .xlsx。导出的是统计摘要。请选择与源文件不同的文件名。
- 只有点击“保存记录”才把计算时间、来源文件名、工作表名、范围、计算方式、列标签和统计摘要写入本机。历史记录不保存源文件路径或原始数据行。记录存放在 `%LOCALAPPDATA%\ColumnLab\History`，可在“历史记录”中复制、再次导出，或逐条删除。关闭程序后仍保留。
- 加密文件或使用紧凑单元格的 .xlsb 请先另存为未加密的 .xlsx。为避免异常工作簿占用过多内存，超过 512 MiB 的源文件或估算内存、超过 256 MiB 的共享字符串表及极端稀疏的大表会被拒绝。可先将所需数据区域另存到较小的文件中。

## 从源码构建

在 64 位 Windows 上使用 .NET 10 SDK。首次构建由 NuGet 还原 ExcelDataReader 3.9.0 及 .NET 运行时组件。请在本说明所在目录运行以下 PowerShell 命令。

```powershell
dotnet build ColumnLab -c Release
dotnet run --project StatsTests -c Release
dotnet run --project VarTests -c Release
dotnet run --project Checks -c Release -- qa
dotnet publish ColumnLab -c Release --self-contained true -r win-x64 -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -o publish
```

发布后的 `publish\ColumnLab.exe` 可单独使用或重命名为 `列析.exe`。程序也可接受一个工作簿路径参数。

- `ColumnLab/WorkbookReader.cs` 负责只读导入。
- `ColumnLab/VarCalculator.cs` 实现历史模拟法滚动分位数。`VarWindow.xaml` 及其后台代码负责参数配置。`ComputedColumns.cs` 将结果加入工作表。`SheetExport.cs` 导出当前完整工作表。`VarTests` 使用逐窗排序的独立参照算法进行对照测试。
- `ColumnLab/SheetView.cs` 处理行列坐标、转置、格式、选择与统计请求。
- `ColumnLab/Statistics.cs` 定义预设统计与数值识别。添加统计方式时同步更新 `MainWindow.xaml` 中对应的按钮和索引。
- `ColumnLab/ResultExport.cs` 负责生成 Excel 和制表符文本。`HistoryStore.cs` 保存本机历史。
- `StatsTests` 是数值内核测试，`Checks` 是 Windows 桌面集成测试。集成测试在指定目录生成截图、测试历史目录和导出样本，不写入实际的历史记录目录。
- ExcelDataReader 的 MIT 许可位于 `ColumnLab/ExcelDataReader-LICENSE.txt`。运行时的第三方声明见 `Licenses` 目录。
