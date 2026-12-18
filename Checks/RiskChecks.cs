using System.Windows;
using System.Windows.Threading;
using System.IO;
using ColumnLab;

static partial class Program
{
    static bool Near(object? value,double other) => value is double x && Math.Abs(x-other)<1e-10;
    static void HideModal(object sender, RoutedEventArgs args)
    {
        if (sender is VarWindow d) {d.Left = -3500; d.Top = -3500;}
    }
    static async Task EnterDialog(MainWindow w, Func<VarWindow, Task> change)
    {
        Exception? error = null;
        bool called = false;
        var op = w.Dispatcher.InvokeAsync(async () =>
        {
            var d = Application.Current.Windows.OfType<VarWindow>().Single();
            called=true;
            try
            {
                await change(d);
                if (d.IsVisible)
                {
                    await Until(()=>!d.IsVisible || d.ErrorNote.IsVisible || d.RunButton.IsEnabled);
                    if (d.IsVisible) throw new Exception("Dialog did not close. "+d.ErrorNote.Text+" "+d.Rule.Text);
                }
            }
            catch (Exception ex) { error=ex; if(d.IsVisible)d.Close(); }
        },DispatcherPriority.ApplicationIdle);
        Click(w.CalculateVar);
        await (await op.Task);
        if (error!=null) throw error;
        if (!called) throw new Exception("VaR command did not open");
    }
    static async Task CheckVar(MainWindow w)
    {
        EventManager.RegisterClassHandler(typeof(VarWindow),FrameworkElement.LoadedEvent,new RoutedEventHandler(HideModal));
        Click(w.Landing.RiskDemo);
        await Until(()=>w.Surface.IsEnabled && w.Current!=null);
        var v=w.ActiveSheet!;
        Test(w.Sheets.SelectedIndex==2 && v.Selected.SetEquals([1]) && v.Rows==261 && v.Columns==4,"risk example");
        await Snap(w,"risk-start");
        await EnterDialog(w,async d =>
        {
            Test(d.SourceKind.SelectedIndex==0 && d.ColumnChoice.SelectedIndex==1 && d.Periods.Text=="5","defaults");
            await Snap(d,"var-options");
            d.Level.Text="100";
            Test(!d.RunButton.IsEnabled,"reject confidence");
            d.Level.Text="95";
            d.Periods.Text="260";
            Test(!d.RunButton.IsEnabled,"reject too large window");
            d.Periods.Text="5";d.Principal.Text="-1";
            Test(!d.RunButton.IsEnabled,"reject principal");
            d.Principal.Text="";
            Test(d.RunButton.IsEnabled,"input recovery");
            Click(d.RunButton);
        });
        await Until(()=>w.Current!=null);
        Test(v.Columns==5 && v.Selected.SetEquals([4]) && v.Title(4).Contains("95%") && v.Title(4).Contains("5期"),"new column selected");
        Test(Enumerable.Range(1,5).All(i=>v.Raw(i,4)==null) && Near(v.Raw(6,4),.036) && v.Text(6,4)=="3.6000%","aligned prior window at E7");
        Test(w.Current!.Lines[0].Valid==255 && w.Current.Lines[0].Blanks==5 && w.Current.Lines[0].Display.EndsWith('%'),"summary on VaR");
        w.Toast.Visibility=Visibility.Collapsed;
        await Snap(w,"var-result");
        w.Width=972;w.Height=638; await Snap(w,"var-compact");w.Width=1140;w.Height=782;
        string path=Path.Combine(root,"滚动VaR.xlsx");
        v.ExportValues(path,"VaR 示例",default);
        var ex=WorkbookReader.ReadSheet(WorkbookReader.Open(path,default),0,default);
        Test(ex.ColumnCount==5 && ex.RowCount==261 && ex.Cell(0,4)!.Equals(v.Title(4)) &&
            ex.Cell(5,4)==null && Near(ex.Cell(6,4),.036) && Near(ex.Cell(1,1),-.04) && ex.Cell(1,0) is DateTime,"export and reload E7");
        for(int r=1;r<=260;r++)
            for(int c=0;c<=4;c++)
                if(!Equals(ex.Cell(r,c),v.Raw(r,c)))throw new Exception($"round-trip differs at {r},{c}");
        Test(true,"all original & VaR values read back");
        w.Sheets.SelectedIndex=0;await Until(()=>w.Surface.IsEnabled);
        w.Sheets.SelectedIndex=2;await Until(()=>w.Surface.IsEnabled && w.Current!=null);
        v=w.ActiveSheet!;
        Test(v.Columns==5 && Near(v.Raw(6,4),.036) && v.Selected.SetEquals([4]),"new column retained across sheets");
        Click(w.Transpose);Test(v.Rows==5 && Near(v.Raw(4,6),.036),"transpose derived column");
        Click(w.Transpose);
        w.Pick(false,2,false);
        await EnterDialog(w,d=>{
            Test(d.SourceKind.SelectedIndex==1,"price type");
            d.Periods.Text="5"; d.Principal.Text="100000";Click(d.RunButton);
            return Task.CompletedTask;
        });
        double first=(double)v.Raw(7,5)!;
        // 6 个净值给出 5 个收益，最大两项损失为 1% 和 2%，95% 分位为 1.8%。
        Test(v.Columns==6 && v.Raw(6,5)==null && Near(v.Raw(7,5),1800),"price VaR 5 returns from 6 prices");
        await EnterDialog(w,d=>{
            d.ColumnChoice.SelectedIndex=3;
            Test(d.SourceKind.SelectedIndex==2 && !d.PrincipalField.IsVisible,"P&L ignores principal");
            Click(d.RunButton);
            return Task.CompletedTask;
        });
        Test(v.Columns==7 && Near(v.Raw(6,6),3600) && Math.Abs((double)v.Raw(7,6)!-first)<1e-8,"P&L and price cash alignment");
        Click(w.Undo);Click(w.Undo);
        Test(v.Columns==5 && v.Selected.SetEquals([2]),"batch undo");
        await EnterDialog(w,d=>{
            d.ColumnChoice.SelectedIndex=1;d.Principal.Text="100,000";Click(d.RunButton);
            return Task.CompletedTask;
        });
        Test(v.Columns==6 && Near(v.Raw(6,5),3600),"cash VaR from returns");
        Click(w.Undo);Click(w.Undo);
        Test(v.Columns==4 && v.Selected.SetEquals([1]),"source fully restored");
        await EnterDialog(w,d=>{
            d.Periods.Text="60";Click(d.RunButton);return Task.CompletedTask;
        });
        await Until(()=> w.Current!=null);
        Test(v.Raw(60,4)==null && Near(v.Raw(61,4),.01356) && w.Current!.Lines[0].Valid==200,"60 periods first result and 200 predictions");
        w.Toast.Visibility=Visibility.Collapsed;
        await Snap(w,"var-long");
        Click(w.Undo);
        await EnterDialog(w,d=>{
            d.Level.Text="99";d.Periods.Text="5";Click(d.RunButton);return Task.CompletedTask;
        });
        await Until(()=> w.Current!=null);
        Test(Near(v.Raw(6,4),.0392) && v.Title(4).Contains("99%"),"confidence parameter changes result");
        Click(w.Undo);
        await EnterDialog(w,d=>{Click(d.CancelButton); return Task.CompletedTask;});
        Test(v.Columns==4,"cancel does not append");
        await EnterDialog(w,async d=>{
            d.ColumnChoice.SelectedIndex=0;Click(d.RunButton);
            await Until(()=>d.ErrorNote.IsVisible);
            Test(d.RunButton.IsEnabled && d.ErrorNote.Text.Contains("A 列"),"non-numeric column error");
            Click(d.CancelButton);
        });
        var mixed=new SheetView(new SheetData(8,1,[["收益率"],["-4%"],[1],[null],[0],[-2],[2],[10]]));
        var risk=mixed.EvaluateVar([0],new(VarSource.PercentPoints,.95,2),default);
        mixed.Append(risk);
        Test(Near(mixed.Raw(3,1),.0375) && mixed.Raw(4,1)==null && mixed.Raw(5,1)==null &&
            Near(mixed.Raw(6,1),.019),"strict gap, current blank and percentage strings");
        mixed.Transposed=true;
        Test(Near(mixed.Raw(1,3),.0375),"derived row values");
        var t=new SheetView(new SheetData(2,5,[["标签","周一","周二","周三","周四"],["盈亏",-2,1,4,5]])){Transposed=true};
        t.Append(t.EvaluateVar([1],new(VarSource.ProfitLoss,.95,2),default));
        Test(t.Columns==3 && Near(t.Raw(3,2),1.85),"append on transposed view");
        t.Transposed=false;
        Test(t.Rows==3 && Near(t.Raw(2,3),1.85),"turn appended column into row");
        t.Undo();Test(t.Rows==2,"undo on opposite orientation");
    }
}
