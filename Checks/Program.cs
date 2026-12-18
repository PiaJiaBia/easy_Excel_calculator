using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Reflection;
using ColumnLab;

static partial class Program
{
    static string root = "";
    static int count;
    [STAThread]
    public static int Main(string[] args)
    {
        root = Path.GetFullPath(args.Length > 0 ? args[0] : "qa");
        Directory.CreateDirectory(root);
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };

        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/ColumnLab;component/Theme.xaml") });
        app.DispatcherUnhandledException += (_,e) => {Console.Error.WriteLine(e.Exception); Environment.Exit(4);};
        app.Startup += async (_,_) =>
        {
            try { await Run(); Console.WriteLine($"PASS {count}");app.Shutdown(); }
            catch (Exception ex) { Console.Error.WriteLine(ex);app.Shutdown(1); }
        };
        return app.Run();
    }
    static void Show(Window w)
    {
        w.ShowActivated = w.ShowInTaskbar = false;
        w.WindowStartupLocation = WindowStartupLocation.Manual;
        w.Top = -4096; w.Left = -4096;
        w.Show();
    }
    static async Task Snap(Window w, string file)
    {
        await Task.Delay(70);
        await w.Dispatcher.InvokeAsync(w.UpdateLayout, DispatcherPriority.ApplicationIdle);
        var visual = (FrameworkElement)w.Content;
        var img = new RenderTargetBitmap((int)visual.ActualWidth, (int)visual.ActualHeight,96,96,PixelFormats.Pbgra32);
        img.Render(visual);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(img));
        using var f = File.Create(Path.Combine(root,file+".png"));
        png.Save(f);
    }
    static void Test(bool ok, string name)
    {
        if(!ok) throw new Exception("FAILED "+name);
        Console.WriteLine("OK "+name);count++;
    }
    static async Task Until(Func<bool> ready)
    {
        for(int i=0; i<300; i++) { if(ready()) return; await Task.Delay(20); }
        throw new TimeoutException();
    }
    static void Click(ButtonBase b) => b.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent,b));
    static async Task Run()
    {
        var store = new HistoryStore(Path.Combine(root,Guid.NewGuid().ToString("N")));
        var w = new MainWindow(store,null);
        Show(w);
        await Snap(w,"start");
        Click(w.Landing.Demo);
        await Until(()=>w.Current!=null);
        await Task.Delay(140);
        await Snap(w,"demo");
        var demo=w.Current!;
        Test(demo.Lines.Length==2 && demo.Lines[0].Value==23.5 && demo.Lines[1].Value==51.25,"sample means");
        Test(demo.Lines[0].Valid==14 && demo.Lines[0].Blanks==1 && demo.Lines[0].Invalid==1,"mixed cells");
        var test = new SheetView(new SheetData(3,3,[["记录","比率","日期"],[1,"12.5%",45162],[2,0.8,45163]]));
        test.Selected.Add(1);
        test.Apply(new(Kind.Percent,3));
        Test(test.Text(1,1)=="12.500%" && test.Text(2,1)=="80.000%", "percent conversion");
        test.MarkedRows.Add(2);
        test.Apply(new(Kind.Number,1));
        Test(test.Text(2,1)=="0.8" && test.Text(1,1)=="12.500%","last edit at intersection");
        test.Transposed=true;
        Test(test.Text(1,2)=="0.8", "format follows transpose");
        test.Transposed=false;
        test.Selected.Clear();test.MarkedRows.Clear();test.Selected.Add(2);
        test.Apply(new(Kind.Date));
        Test(test.Text(1,2)==DateTime.FromOADate(45162).ToString("yyyy-MM-dd") && !test.IsNumber(1,2),"dates");
        var mm = (MenuItem)w.FormatMenu.ContextMenu.Items[1];
        mm.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent,mm));
        await Until(()=>w.Current!=null);
        Click(w.More);Click(w.Less);Click(w.Less);
        await Until(()=>w.Current!=null);
        Test(w.Current!.Lines[1].Value==51.25,"precision does not change results");
        for(int i=0;i<4;i++) Click(w.Undo);
        await Until(()=>w.Current!=null);
        Test(w.Current!.Lines[0].Value==23.5 && !w.Undo.IsEnabled,"rapid calculation changes");
        Click(w.SaveHistory);
        var entry=store.Load(out int ignored).Single();
        Test(entry.Report.Lines.SequenceEqual(demo.Lines) && ignored==0,"history");
        var hw = new HistoryWindow(store,(_,_)=>{});
        Show(hw);
        await Until(()=>hw.Records.SelectedIndex==0);
        await Snap(hw,"history"); hw.Close();
        store.Delete(entry.Id);
        Test(store.Load(out _).Count==0,"delete history");
        var guide=new Guide(); Show(guide); await Snap(guide,"help");guide.Close();
        string path=Path.Combine(root,"导出.xlsx");
        ResultExport.Write(path,demo);
        var ex=WorkbookReader.ReadSheet(WorkbookReader.Open(path,default),0,default);
        Test(ex.Cell(8,1) is 23.5 && ex.Cell(9,1) is 51.25 && ex.Cell(7,1) is "均值","export & read");
        Test(ResultExport.ToTsv(demo).Contains("\t23.5\t14\t1\t1"),"clipboard text");
        double[] expected=[23.5,329,23.5,24.9,22.1,14];
        for(int i=5;i>=0;i--)
        {
            var radio = (RadioButton)w.Operations.Children[i]; radio.IsChecked=true; Click(radio);
            Test(w.Current?.Lines[0].Value==expected[i],"operation "+i);
        }
        var format = (MenuItem)w.FormatMenu.ContextMenu.Items[3];
        format.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent,format));
        await Until(()=>w.Current!=null);
        Test(w.Current!.Lines[0].Valid==0,"text formatting");
        Click(w.Undo); await Until(()=>w.Current!=null);
        Test(w.Current!.Lines[0].Valid==14,"undo");
        w.Pick(true,1,false);
        format.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent,format));
        await Until(()=>w.Current!=null);
        Test(w.Current!.Lines[0].Valid==13 && w.Current.Lines[1].Valid==15,"row formatting");
        Click(w.Undo); await Until(()=>w.Current!=null);
        Click(w.ClearRows);
        w.Height=638; w.Width=972;w.Toast.Visibility=Visibility.Collapsed;
        await Snap(w,"compact");
        w.Width=1140; w.Height=782;
        w.Sheets.SelectedIndex=1;
        await Until(()=>w.Surface.IsEnabled);
        w.Pick(false,0,false);
        w.Pick(false,3,true);
        await Until(()=>w.Current!=null);
        Test(w.Current!.Lines.Select(x=>x.Value).SequenceEqual(new double?[]{6.5,2.5,2.2,2.6}),"switch & Shift");
        w.Sheets.SelectedIndex=0;await Until(()=>w.Surface.IsEnabled && w.Current!=null);
        Test(w.Current!.Lines[0].Value==23.5,"restore sheet");
        Click(w.Transpose);Test(w.Current==null,"reset selection on transpose");
        w.Pick(false,1,false);await Until(()=>w.Current!=null);
        Test(w.Current!.Lines[0].Valid==2,"transposed data");
        Click(w.CloseBook);
        await CheckVar(w);
        Click(w.CloseBook);
        string edge=Path.Combine(AppContext.BaseDirectory,"边界测试.xlsx");
        var data = new DataObject(DataFormats.FileDrop, new[]{edge});
        var ctor=typeof(DragEventArgs).GetConstructors(BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public).First(c=>c.GetParameters().Length==5);
        Console.WriteLine(ctor);
        var drop=(DragEventArgs)ctor.Invoke([data,DragDropKeyStates.None,DragDropEffects.Copy,w,new Point(100,100)]);
        drop.RoutedEvent=DragDrop.PreviewDropEvent;
        w.RaiseEvent(drop);
        await Until(()=>w.Workspace.IsVisible && w.Surface.IsEnabled);
        Test(w.Sheets.SelectedItem.ToString()=="长表","file drop");
        w.Pick(false,1,false);w.Pick(false,2,false);w.Pick(false,26,false);w.Pick(false,27,false);w.Pick(false,28,false);
        await Until(()=>w.Current!=null);
        Test(w.Current!.Lines.Select(x=>x.Value).SequenceEqual(new double?[]{125.5,-124.5,-125,1,88.5}),"all rows, duplicate header, AA-AC");
        w.Preview.RevealColumn(28);
        await Snap(w,"wide");
        w.Sheets.SelectedIndex=2; await Until(()=>w.Surface.IsEnabled);
        Test(w.EmptySheet.IsVisible && w.Current==null,"empty sheet");
        w.Sheets.SelectedIndex=3; await Until(()=>w.Surface.IsEnabled);
        w.Pick(false,1,false);
        await Until(()=>w.Current!=null); Test(w.Current!.Lines[0].Value==-1,"cached formulas");
        await w.Import(Path.Combine(AppContext.BaseDirectory,"旧格式.xls"));
        w.Header.IsChecked=false;Click(w.Header);w.Pick(false,0,false);w.Pick(false,1,false);
        await Until(()=>w.Current!=null);Test(w.Current!.Lines[0].Value==1.5 && w.Current!.Lines[1].Value==12.5,"xls no header");
        await EnterDialog(w,d=>{d.Periods.Text="2";Click(d.RunButton);return Task.CompletedTask;});
        await Until(()=>w.Current!=null);
        Test(w.ActiveSheet!.Columns==4 && w.ActiveSheet.Generated(2)!=null && w.ActiveSheet.Generated(3)!=null,"two results appended without header");
        w.ActiveSheet.ExportValues(path,"无表头",default);
        ex=WorkbookReader.ReadSheet(WorkbookReader.Open(path,default),0,default);
        Test(ex.RowCount==5 && ex.Cell(0,2) is string && ex.Cell(1,0)!.Equals(w.ActiveSheet.Raw(0,0)) && ex.Cell(3,2)!.Equals(w.ActiveSheet.Raw(2,2)),"no-header export alignment");
        w.Close();
    }
}
