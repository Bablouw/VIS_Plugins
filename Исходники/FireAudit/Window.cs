using ComboBox=System.Windows.Controls.ComboBox;
using TextBox=System.Windows.Controls.TextBox;
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Shapes;
using Autodesk.Revit.UI;
using DB=Autodesk.Revit.DB;

namespace FireAudit
{
    public sealed class Command : IExternalCommand
    {
        public Result Execute(ExternalCommandData data,ref string message,DB.ElementSet set)
        {
            var ui=data.Application.ActiveUIDocument;
            if(ui==null || ui.Document.IsFamilyDocument)
            {
                TaskDialog.Show("Аудит извещателей","Откройте проект Revit.");
                return Result.Cancelled;
            }
            AuditWindow.Open(data.Application);
            return Result.Succeeded;
        }
    }

    internal partial class AuditWindow : Window
    {
        UIDocument ui;
        readonly ComboBox scope=Choice("Активный вид","Вся модель"), kind=Choice("Помещения","Пространства");
        readonly ComboBox source=Choice("Текущая модель"), levels=Choice();
        readonly List<DB.RevitLinkInstance> links;
        readonly List<DB.Level> arLevels=new List<DB.Level>();
        readonly TextBlock levelLabel=new TextBlock{Text="Уровень АР"};
        readonly TextBlock hint=new TextBlock{Foreground=Brushes.SaddleBrown,Margin=new Thickness(8),TextWrapping=TextWrapping.Wrap};
        DB.RevitLinkInstance Link => source.SelectedIndex>0 ? links[source.SelectedIndex-1] : null;
        readonly DataGrid bands=GridFor(false), grid=GridFor(true);
        readonly ListBox families=new ListBox{Margin=new Thickness(5),Width=370};
        readonly TextBlock heading=new TextBlock{FontSize=16,FontWeight=FontWeights.SemiBold,Margin=new Thickness(5),TextWrapping=TextWrapping.Wrap};
        readonly List<FamilyRule> available=new List<FamilyRule>();
        readonly CheckBox mergeRooms=new CheckBox{Content="Объединять помещения без перегородок",
            ToolTip="Только помещения одного уровня с общим участком линии разделения. Помещения с дверью между ними остаются раздельными.",
            VerticalAlignment=VerticalAlignment.Center};
        Rules profile;
        FamilyRule Current => families.SelectedIndex<0 ? null : available[families.SelectedIndex];
        readonly CheckBox only=new CheckBox{Content="Только замечания",VerticalAlignment=VerticalAlignment.Center};
        readonly TextBlock caption=new TextBlock{Margin=new Thickness(5),TextWrapping=TextWrapping.Wrap,FontWeight=FontWeights.SemiBold};
        readonly TextBlock legend=new TextBlock{Margin=new Thickness(5),TextWrapping=TextWrapping.Wrap};
        readonly Canvas plan=new Canvas{Background=Brushes.AliceBlue,ClipToBounds=true};
        readonly TextBlock status=new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new Thickness(4,8,4,8)};
        readonly TabControl tabs=new TabControl();
        List<Row> rows=new List<Row>();
        string summary="";
        static readonly string[] columns={"Имя помещения","Номер","Результат","Уровень","м²","H, м","Покрытие","Извещатели","Семейства и радиусы","Граница, м","Мин. пара, м","ID","ID устройств","Источник помещений","Тип ID"};
        static readonly string[] fields={"Name","Number","Status","Level","Area","ReportHeight","Coverage","Actual","Details","Wall","Pair","ReportIds","DeviceIds","Source","IdKind"};
        static ComboBox Choice(params string[] labels)
        {
            var c=new ComboBox{MinWidth=135,MaxWidth=370};
            foreach(var s in labels)c.Items.Add(s);
            c.SelectedIndex=0;
            return c;
        }
        static DataGrid GridFor(bool read)=>new DataGrid{AutoGenerateColumns=false,IsReadOnly=read,
            CanUserAddRows=!read,CanUserDeleteRows=!read,CanUserSortColumns=read,SelectionMode=DataGridSelectionMode.Single,
            HeadersVisibility=read?DataGridHeadersVisibility.Column:DataGridHeadersVisibility.All,
            AlternatingRowBackground=Brushes.AliceBlue,GridLinesVisibility=DataGridGridLinesVisibility.Horizontal,
            HorizontalGridLinesBrush=Brushes.Gainsboro,RowHeight=29,ColumnHeaderHeight=32,Margin=new Thickness(4)};
        static void Column(DataGrid g,string label,string field,int width,bool number=false)
        {
            g.Columns.Add(new DataGridTextColumn{Header=label,Width=width,Binding=new Binding(field){
                Mode=g.IsReadOnly?BindingMode.OneWay:BindingMode.TwoWay,StringFormat=number?"0.##":null}});
        }
        Button Button(string label,Action action,bool main=false)
        {
            var b=new Button{Content=label,Padding=new Thickness(14,5,14,5),Margin=new Thickness(4)};
            if(main){b.Background=Brushes.SteelBlue;b.Foreground=Brushes.White;b.FontWeight=FontWeights.SemiBold;}
            b.Click+=(s,e)=>Try(action);
            return b;
        }
        void Try(Action a){try{a();}catch(Exception e){MessageBox.Show(this,e.GetBaseException().Message,"Аудит извещателей");}}
        static void Add(DockPanel panel,UIElement child,Dock side=Dock.Top){DockPanel.SetDock(child,side);panel.Children.Add(child);}
        static WrapPanel Line(params object[] items)
        {
            var p=new WrapPanel{Margin=new Thickness(3)};
            foreach(var item in items)
            {
                var e=item as FrameworkElement ?? new TextBlock{Text=item.ToString()};
                if(!(e is Button)){e.VerticalAlignment=VerticalAlignment.Center;e.Margin=new Thickness(5);}
                if(e is TextBox)e.Width=75;
                if(e is TextBox || e is ComboBox)e.Height=26;
                p.Children.Add(e);
            }
            return p;
        }
        public AuditWindow(UIDocument doc)
        {
            ui=doc;
            project=doc.Document;
            Title="Аудит извещателей   /   Revit 2022   ·   "+typeof(Command).Module.ModuleVersionId.ToString("N").Substring(0,8);
            Width=Math.Min(1250,SystemParameters.WorkArea.Width*0.94);
            Height=Math.Min(780,SystemParameters.WorkArea.Height*0.92);
            WindowStartupLocation=WindowStartupLocation.CenterOwner;
            FontFamily=new FontFamily("Segoe UI");FontSize=13;
            var root=new DockPanel{Margin=new Thickness(14)};
            Content=root;
            Add(root,Line(scope,kind,mergeRooms,Button("Проверить",Run,true)));
            links=Scan.Links(ui.Document).ToList();
            foreach(var instance in links)source.Items.Add(Scan.Label(instance));
            source.MaxWidth=550;
            source.MinWidth=260;
            Add(root,Line("Источник помещений",source,levelLabel,levels));
            Add(root,hint);
            Add(root,status,Dock.Bottom);
            root.Children.Add(tabs);
            var editor=new DockPanel{Margin=new Thickness(12)};
            tabs.Items.Add(new TabItem{Header="  Правила проверки  ",Content=editor});
            Add(editor,new TextBlock{Text="Отметьте семейства для совместной проверки. Выберите строку семейства, чтобы изменить его радиусы. Радиус действует до указанной высоты включительно.",
                Margin=new Thickness(5),TextWrapping=TextWrapping.Wrap});
            Add(editor,Line(Button("Сохранить правила",Save,true),Button("Удалить диапазон",Delete),
                Button("Пример для семейства",Example)),Dock.Bottom);
            Add(editor,families,Dock.Left);
            Add(editor,heading);
            Column(bands,"Высота до, м","Height",170);
            Column(bands,"Радиус покрытия, м","Radius",200);
            editor.Children.Add(bands);
            families.SelectionChanged+=(s,e)=>ShowBands();
            var result=new DockPanel();
            tabs.Items.Add(new TabItem{Header="  Результаты  ",Content=result});
            var compact= new CheckBox{Content="Компактно",VerticalAlignment=VerticalAlignment.Center};
            Add(result,Line(only,compact,Button("Выделить",()=>Select(false)),Button("Показать",()=>Select(true)),
                Button("Экспорт CSV",Export),Button("Копировать сводку",()=>Clipboard.SetText(summary))));
            var right=new DockPanel{Width=280,Margin=new Thickness(5)};
            double fullWidth=Width;
            compact.Click+=(s,e)=>{
                bool small=compact.IsChecked==true;
                right.Visibility=small?Visibility.Collapsed:Visibility.Visible;
                if(small){fullWidth=Width;Width=Math.Min(Width,660);}
                else Width=fullWidth;
            };
            Add(right,caption);
            Add(right,legend,Dock.Bottom);
            right.Children.Add(plan); Add(result,right,Dock.Right);
            int[] widths={210,75,220,110,70,70,110,100,300,110,110,95,190,240,160};
            for(int i=0;i<fields.Length;i++)Column(grid,columns[i],fields[i],widths[i],i==4||i==9||i==10);
            grid.FrozenColumnCount=1;
            Add(result,new TextBlock{Text="Двойной щелчок по строке приближает помещение на открытом плане.",Margin=new Thickness(6),TextWrapping=TextWrapping.Wrap},Dock.Bottom);
            result.Children.Add(grid);
            grid.SelectionChanged+=(s,e)=>Draw();plan.SizeChanged+=(s,e)=>Draw();
            grid.MouseDoubleClick+=(s,e)=>{
                if(e.OriginalSource is DependencyObject child &&
                    ItemsControl.ContainerFromElement(grid,child) is DataGridRow line && line.Item is Row row)
                {
                    e.Handled=true;
                    Try(()=>Post(()=>Navigate(row,true)));
                }
            };
            mergeRooms.Click+=(s,e)=>Clear();
            kind.SelectionChanged+=(s,e)=>mergeRooms.IsEnabled=kind.SelectedIndex==0;
            only.Click+=(s,e)=>Filter();
            foreach(var c in new[]{scope,source})c.SelectionChanged+=(s,e)=>{Clear();Try(()=>Post(RefreshSource));};
            foreach(var c in new[]{kind,levels})c.SelectionChanged+=(s,e)=>Clear();
            RefreshSource();
            bands.BeginningEdit+=(s,e)=>Clear();
            Rules saved;
            try{saved=Rules.Load();}
            catch(Exception e)
            {
                Fill(Rules.Example());
                status.Text="Не удалось прочитать правила. Загружен пример. "+e.Message;
                return;
            }
            Fill(saved);
        }
        void RefreshSource()
        {
            Clear();
            var link=Link;
            bool byLevel=link!=null && scope.SelectedIndex==0;
            kind.IsEnabled=link==null;
            if(link!=null)kind.SelectedIndex=0;
            levelLabel.Visibility=levels.Visibility=byLevel?Visibility.Visible:Visibility.Collapsed;
            levels.Items.Clear();
            arLevels.Clear();
            hint.Text="Тестовая проверка. Сверьте правила проекта. Извещатели берутся из текущей модели. ";
            if(links.Count==0) hint.Text+="Загруженных связей нет.";
            if(!byLevel)return;
            hint.Text+="Проверяются видимые на виде устройства и все помещения выбранного уровня АР, включая помещения за границей вида.";
            var doc=link.GetLinkDocument();
            var roomLevels=new HashSet<int>(new DB.FilteredElementCollector(doc).OfCategory(DB.BuiltInCategory.OST_Rooms).WhereElementIsNotElementType()
                .OfType<DB.Architecture.Room>().Where(r=>r.Location!=null).Select(r=>r.LevelId.IntegerValue));
            arLevels.AddRange(new DB.FilteredElementCollector(doc).OfClass(typeof(DB.Level)).Cast<DB.Level>()
                .Where(l=>roomLevels.Contains(l.Id.IntegerValue)).OrderBy(l=>l.ProjectElevation));
            foreach(var level in arLevels)levels.Items.Add(level.Name);
            var active=ui.Document.ActiveView.GenLevel;
            if(arLevels.Count==0)hint.Text="В выбранной связи нет уровней с размещёнными помещениями.";
            else if(active!=null)
            {
                var transform=link.GetTotalTransform();
                var closest=arLevels.OrderBy(l=>Math.Abs(transform.OfPoint(new DB.XYZ(0,0,l.ProjectElevation)).Z-active.ProjectElevation)).First();
                levels.SelectedIndex=arLevels.IndexOf(closest);
            }
            else if(arLevels.Count==1) levels.SelectedIndex=0;
        }
        void Clear(){rows.Clear();summary="";grid.ItemsSource=null;status.Text="Проверьте правила и нажмите «Проверить».";}
        void Fill(Rules r)
        {
            Clear();
            profile=r;
            mergeRooms.IsChecked=r.MergeRooms;
            var names=Scan.Devices(ui.Document,false).Select(d=>d.Symbol.FamilyName).Distinct().OrderBy(x=>x);
            foreach(var name in names)
            {
                var rule=profile.For(name);
                available.Add(rule);
                rule.Bands.CollectionChanged+=(s,e)=>Clear();
                var check=new CheckBox{ToolTip="Включить в проверку",IsChecked=rule.Enabled,VerticalAlignment=VerticalAlignment.Center};
                var line=new DockPanel();
                Add(line,check,Dock.Left);
                line.Children.Add(new TextBlock{Text=name,ToolTip=name,Margin=new Thickness(9,0,0,0),TextWrapping=TextWrapping.Wrap,MaxWidth=290});
                var item=new ListBoxItem{Content=line,Padding=new Thickness(6)};
                check.Click+=(s,e)=>{
                    item.IsSelected=true;
                    rule.Enabled=check.IsChecked==true;
                    Clear();
                };
                families.Items.Add(item);
            }
            if(available.Count>0)families.SelectedIndex=Math.Max(0,available.FindIndex(x=>x.Enabled));
            else heading.Text="В текущей модели нет устройств пожарной сигнализации.";
        }
        void ShowBands()
        {
            bands.CommitEdit(DataGridEditingUnit.Cell,true);
            bands.CommitEdit(DataGridEditingUnit.Row,true);
            heading.Text=Current?.Name;
            bands.ItemsSource=Current?.Bands;
        }
        void Example()
        {
            if(Current==null)return;
            Current.Bands=Rules.Example().For(Current.Name).Bands;
            ShowBands();Clear();
        }
        void Delete()
        {
            var b=bands.SelectedItem as Band;
            if(b!=null){bands.CancelEdit();bands.CancelEdit(DataGridEditingUnit.Row);((IList<Band>)bands.ItemsSource).Remove(b);Clear();}
        }
        Dictionary<string,FamilyRule> Read()
        {
            if(!bands.CommitEdit(DataGridEditingUnit.Cell,true)||!bands.CommitEdit(DataGridEditingUnit.Row,true))
                throw new Exception("Завершите ввод диапазона.");
            var selected=available.Where(x=>x.Enabled).ToDictionary(x=>x.Name);
            if(selected.Count==0)throw new FormatException("Отметьте хотя бы одно семейство на вкладке правил.");
            foreach(var item in selected.Values)
            {
                try{item.Validate();}
                catch(FormatException e){throw new FormatException("«"+item.Name+"». "+e.Message);}
            }
            return selected;
        }
        void Save(){Read();profile.MergeRooms=mergeRooms.IsChecked==true;profile.Save();status.Text="Семейства и радиусы сохранены в локальном профиле.";}
        void Run()
        {
            Clear();
            var rules=Read();
            Post(()=>ScanModel(rules));
        }
        void ScanModel(Dictionary<string,FamilyRule> rules)
        {
            if(Link!=null && (!Link.IsValidObject || Link.GetLinkDocument()==null))
                throw new InvalidOperationException("Связь изменилась. Откройте аудит заново.");
            rows=Scan.Run(ui.Document,scope.SelectedIndex==0,kind.SelectedIndex==1,
                rules,Link,
                levels.SelectedIndex<0?null:arLevels[levels.SelectedIndex],mergeRooms.IsChecked==true,out string note);
            summary=note+" · строк с замечаниями "+rows.Count(r=>r.Issues.Count>0)+" · семейств "+rules.Count+" · "+scope.Text+" · "+kind.Text;
            status.Text=summary;tabs.SelectedIndex=1;Filter();
        }
        void Filter(){grid.ItemsSource=rows.Where(r=>only.IsChecked!=true||r.Issues.Count>0).ToList();grid.SelectedIndex=0;}
        void Select(bool zoom)
        {
            if(grid.SelectedItem is Row row)Post(()=>Navigate(row,zoom));
        }
        static string Quote(object value)
        {
            string s=value?.ToString()??"";
            if(s.Length>0 && "=+-@\t\r".Contains(s[0]))s="'"+s;
            return "\""+s.Replace("\"","\"\"")+"\"";
        }
        void Export()
        {
            if(grid.Items.Count==0)throw new Exception("Нет строк для экспорта.");
            var dialog=new Microsoft.Win32.SaveFileDialog{FileName="Аудит извещателей.csv",Filter="CSV|*.csv",
                InitialDirectory=Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)};
            if(dialog.ShowDialog(this)!=true)return;
            string path=dialog.FileName;
            if(path.StartsWith(@"\\") || new DriveInfo(System.IO.Path.GetPathRoot(path)).DriveType!=DriveType.Fixed)
                throw new Exception("Выберите локальный диск.");
            using(var f=new StreamWriter(path,false,new UTF8Encoding(true)))
            {
                f.WriteLine(string.Join(";",columns.Select(Quote)));
                foreach(Row r in grid.Items)
                    f.WriteLine(string.Join(";",fields.Select(n=>Quote(typeof(Row).GetProperty(n).GetValue(r)))));
            }
            status.Text="Сохранено строк "+grid.Items.Count+" · "+path;
        }
        void Draw()=>Preview.Draw(plan,caption,legend,grid.SelectedItem as Row);
    }
}
