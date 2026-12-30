using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace CodexPilot {
internal class Editor {
    readonly Window win;
    readonly StackPanel body=new StackPanel(), projectCard=new StackPanel(), promptCard=new StackPanel(),
        scheduleCard=new StackPanel(), relayCard=new StackPanel(), metaCard=new StackPanel();
    readonly Border projectBoxCard, promptBoxCard, scheduleBoxCard, relayBoxCard, attachBox;
    readonly WrapPanel fileChips=new WrapPanel{Margin=new Thickness(0,6,0,0)};
    readonly ComboBox kind=new ComboBox(), projectBox=new ComboBox();
    readonly ModelChoice choice;
    readonly Picker picker;
    readonly Button ok, clearFilesBtn;
    readonly ColumnDefinition side=new ColumnDefinition();
    readonly Border pickerCard;
    readonly TextBox name=new TextBox(), priority=new TextBox(), text=new TextBox(), at=new TextBox();
    readonly RelayAccounts accounts;
    readonly TextBlock note=new TextBlock(), error=new TextBlock(), cwdHint=new TextBlock(), attachHint=new TextBlock(), promptLabel;
    readonly Grid namePrioRow=new Grid();
    readonly CheckBox continueOnLimit=new CheckBox {Content="执行中若因额度耗尽中断，自动转为续跑",Margin=new Thickness(0,10,0,0),
        ToolTip="额度可用时先发送上方提示词；若该轮再次因 5 小时额度耗尽中断，将自动转为普通对话续跑直至完成。"};
    readonly CheckBox enabled=new CheckBox {Content="保存后启用",VerticalAlignment=VerticalAlignment.Center};
    readonly List<string> types=new List<string>();
    readonly Dictionary<string,Button> pills=new Dictionary<string,Button>();
    readonly List<ProjectOption> projectOptions=new List<ProjectOption>();
    readonly List<string> attachedFiles=new List<string>();
    string normalText="",newChatText="",resumeText=Continuation.DefaultText,relayText=Continuation.DefaultText,previous="";
    string currentCwd="";
    bool bindingProjects;
    public Job Result;

    static Border Card(UIElement child,Thickness? margin=null) {
        return new Border{Background=Brushes.White,BorderBrush=MainView.Brush("#E5E7EB"),BorderThickness=new Thickness(1),
            CornerRadius=new CornerRadius(10),Padding=new Thickness(14,12,14,12),Margin=margin??new Thickness(0,0,0,10),Child=child};
    }
    static TextBlock Label(string title,double top=0) {
        return new TextBlock{Text=title,Margin=new Thickness(0,top,0,5),Foreground=MainView.Brush("#4B5563"),FontSize=12.5,FontWeight=FontWeights.Medium};
    }
    void AddType(string value,string label) {types.Add(value);kind.Items.Add(label);}

    public Editor(Window owner,Job old,bool helloExists,ReadConnection connection,Func<Window,bool> unlockRelay=null) {
        win=new Window {Owner=owner,Title=old==null?"新建任务":"编辑任务",WindowStartupLocation=WindowStartupLocation.CenterOwner,
            ResizeMode=ResizeMode.CanResizeWithGrip};
        MainView.ApplyTheme(win,owner);
        var switchStyle=(Style)win.FindResource("Switch");
        var secondaryStyle=(Style)win.FindResource("Secondary");
        var primaryStyle=(Style)win.FindResource("Primary");
        var segStyle=(Style)win.FindResource("Seg");
        continueOnLimit.Style=switchStyle;
        enabled.Style=switchStyle;

        var job=old??new Job();
        picker=new Picker(win,connection,job.Thread);
        currentCwd=job.Cwd??"";
        if(job.Files!=null) attachedFiles.AddRange(job.Files.Where(f=>!String.IsNullOrWhiteSpace(f)).Distinct(StringComparer.OrdinalIgnoreCase));

        // Preserve backing types index order (goal=0, prompt=1, resume=2, relay=3, newchat=4, [full, daily]).
        AddType("goal","Goal 自动续跑");
        AddType("prompt","向已有对话发送提示词");
        AddType("resume","普通对话自动续跑");
        AddType("relay","双账号接力");
        AddType("newchat","新建对话并发送");
        if(!helloExists || job.Hello) {
            AddType("full","Hello · 满额");
            AddType("daily","Hello · 每日定时");
        }

        // Root shell: Header (Top), Footer (Bottom), Main Split (Fill)
        var root=new DockPanel{Background=MainView.Brush("#F5F6F8")};
        win.Content=root;
        win.Closed+=(s,e)=>{picker.Close();accounts.Close();};

        // Top Header with Modern Segmented Mode Bar
        var headerStack=new StackPanel{Margin=new Thickness(18,12,18,12)};
        var headerTop=new DockPanel();
        var titleBlock=new TextBlock{Text=old==null?"新建自动任务":"编辑自动任务",FontSize=15.5,FontWeight=FontWeights.SemiBold,Foreground=MainView.Brush("#111827")};
        headerTop.Children.Add(titleBlock);
        headerStack.Children.Add(headerTop);

        var pillTrack=new Border{Background=MainView.Brush("#F3F4F6"),CornerRadius=new CornerRadius(8),Padding=new Thickness(3),
            Margin=new Thickness(0,9,0,0),HorizontalAlignment=HorizontalAlignment.Left};
        var pillRow=new WrapPanel();
        pillTrack.Child=pillRow;
        var visualOrder=new[]{
            Tuple.Create("newchat","新建对话"),
            Tuple.Create("prompt","发送提示词"),
            Tuple.Create("resume","对话续跑"),
            Tuple.Create("goal","Goal 续跑"),
            Tuple.Create("relay","双账号接力"),
            Tuple.Create("full","满额 Hello"),
            Tuple.Create("daily","定时 Hello")
        };
        foreach(var item in visualOrder) {
            if(!types.Contains(item.Item1)) continue;
            string code=item.Item1;
            var btn=new Button{Content=item.Item2,Style=segStyle,Padding=new Thickness(11,5,11,5),Margin=new Thickness(0,0,2,0)};
            btn.Click+=(s,e)=>{
                if(code=="relay" && (unlockRelay==null || !unlockRelay(win))) return;
                kind.SelectedIndex=types.IndexOf(code);
            };
            pills[code]=btn;
            pillRow.Children.Add(btn);
        }
        headerStack.Children.Add(pillTrack);

        note.Foreground=MainView.Brush("#6B7280");note.FontSize=12.5;note.TextWrapping=TextWrapping.Wrap;
        note.Margin=new Thickness(0,8,0,0);note.LineHeight=19;
        headerStack.Children.Add(note);
        var headerBorder=new Border{Background=Brushes.White,BorderBrush=MainView.Brush("#E5E7EB"),BorderThickness=new Thickness(0,0,0,1),Child=headerStack};
        DockPanel.SetDock(headerBorder,Dock.Top);
        root.Children.Add(headerBorder);

        // Bottom Footer Bar
        var footerDock=new DockPanel{Margin=new Thickness(18,11,18,11)};
        var actionButtons=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right};
        var cancel=new Button{Content="取消",Style=secondaryStyle,IsCancel=true,Margin=new Thickness(0,0,8,0),MinWidth=74};
        ok=new Button{Content="保存任务",Style=primaryStyle,MinWidth=88};
        actionButtons.Children.Add(cancel);actionButtons.Children.Add(ok);
        DockPanel.SetDock(actionButtons,Dock.Right);
        footerDock.Children.Add(actionButtons);
        var leftFooter=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
        enabled.IsChecked=old==null || job.Enabled;
        leftFooter.Children.Add(enabled);
        error.Foreground=MainView.Brush("#DC2626");error.FontSize=12.5;error.TextWrapping=TextWrapping.Wrap;
        error.Margin=new Thickness(14,0,10,0);error.VerticalAlignment=VerticalAlignment.Center;
        leftFooter.Children.Add(error);
        footerDock.Children.Add(leftFooter);
        var footerBorder=new Border{Background=Brushes.White,BorderBrush=MainView.Brush("#E5E7EB"),BorderThickness=new Thickness(0,1,0,0),Child=footerDock};
        DockPanel.SetDock(footerBorder,Dock.Bottom);
        root.Children.Add(footerBorder);

        // Content Grid: Left Picker Card + Right Form Cards
        var layout=new Grid{Margin=new Thickness(16,12,16,12)};
        layout.ColumnDefinitions.Add(side);
        layout.ColumnDefinitions.Add(new ColumnDefinition());
        picker.View.Margin=new Thickness(0);
        pickerCard=Card(picker.View,new Thickness(0,0,12,0));
        layout.Children.Add(pickerCard);

        var scroll=new ScrollViewer{VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,Content=body};
        Grid.SetColumn(scroll,1);
        layout.Children.Add(scroll);
        root.Children.Add(layout);

        // 1. Project / Working Directory Card (newchat)
        var projHead=new DockPanel{Margin=new Thickness(0,0,0,6)};
        var browseProj=new Button{Content="浏览文件夹…",Style=secondaryStyle,Padding=new Thickness(10,4,10,4),FontSize=12.5};
        browseProj.Click+=(s,e)=>BrowseProjectFolder();
        DockPanel.SetDock(browseProj,Dock.Right);
        projHead.Children.Add(browseProj);
        projHead.Children.Add(new TextBlock{Text="项目与工作目录",FontSize=13,FontWeight=FontWeights.SemiBold,Foreground=MainView.Brush("#111827"),VerticalAlignment=VerticalAlignment.Center});
        projectCard.Children.Add(projHead);
        projectBox.MaxDropDownHeight=240;
        projectBox.SelectionChanged+=(s,e)=>{
            if(bindingProjects) return;
            var sel=projectBox.SelectedItem as ProjectOption;
            if(sel!=null) {currentCwd=sel.Path;UpdateCwdHint();}
        };
        projectCard.Children.Add(projectBox);
        cwdHint.FontSize=12;cwdHint.Foreground=MainView.Brush("#6B7280");cwdHint.Margin=new Thickness(0,6,0,0);
        cwdHint.TextTrimming=TextTrimming.CharacterEllipsis;
        projectCard.Children.Add(cwdHint);
        projectBoxCard=Card(projectCard);
        body.Children.Add(projectBoxCard);

        // 2. Prompt & Attachments Card
        promptLabel=Label("提示词");
        promptLabel.FontSize=13;promptLabel.FontWeight=FontWeights.SemiBold;promptLabel.Foreground=MainView.Brush("#111827");
        promptCard.Children.Add(promptLabel);
        if(job.Kind=="resume") resumeText=job.Text;
        else if(job.Kind=="relay") relayText=job.Text;
        else if(job.Kind=="newchat") newChatText=job.Text;
        else normalText=job.Text;
        text.Height=98;text.TextWrapping=TextWrapping.Wrap;text.AcceptsReturn=true;text.VerticalScrollBarVisibility=ScrollBarVisibility.Auto;
        text.VerticalContentAlignment=VerticalAlignment.Top;
        promptCard.Children.Add(text);

        // File Attachment Zone (newchat + prompt)
        var attachPanel=new StackPanel();
        var attachHead=new DockPanel();
        clearFilesBtn=new Button{Content="清空",Style=(Style)win.FindResource(typeof(Button)),Padding=new Thickness(7,3,7,3),FontSize=12,Foreground=MainView.Brush("#6B7280")};
        clearFilesBtn.Click+=(s,e)=>{attachedFiles.Clear();RenderFiles();};
        var addFilesBtn=new Button{Content="＋ 添加文件 / 图片",Style=secondaryStyle,Padding=new Thickness(10,4,10,4),FontSize=12};
        addFilesBtn.Click+=(s,e)=>BrowseFiles();
        DockPanel.SetDock(clearFilesBtn,Dock.Right);
        DockPanel.SetDock(addFilesBtn,Dock.Right);
        attachHead.Children.Add(clearFilesBtn);
        attachHead.Children.Add(addFilesBtn);
        attachHint.FontSize=12;attachHint.Foreground=MainView.Brush("#6B7280");attachHint.VerticalAlignment=VerticalAlignment.Center;
        attachHead.Children.Add(attachHint);
        attachPanel.Children.Add(attachHead);
        attachPanel.Children.Add(fileChips);
        attachBox=new Border{Background=MainView.Brush("#F9FAFB"),BorderBrush=MainView.Brush("#E5E7EB"),BorderThickness=new Thickness(1),
            CornerRadius=new CornerRadius(8),Padding=new Thickness(10,8,10,8),Margin=new Thickness(0,9,0,0),AllowDrop=true,Child=attachPanel};
        promptCard.Children.Add(attachBox);

        continueOnLimit.IsChecked=old==null || (job.Kind!="prompt" && job.Kind!="newchat") || job.ContinueOnLimit;
        promptCard.Children.Add(continueOnLimit);
        promptBoxCard=Card(promptCard);
        // Handle file drags before the prompt TextBox's own text drop handling.
        promptBoxCard.PreviewDragEnter+=PreviewFileDrag;
        promptBoxCard.PreviewDragOver+=PreviewFileDrag;
        promptBoxCard.PreviewDrop+=(s,e)=>{
            if(!AcceptFileDrag(e)) return;
            var dropped=e.Data.GetData(DataFormats.FileDrop) as string[];
            if(dropped!=null) AddFiles(dropped);
        };
        body.Children.Add(promptBoxCard);

        // 3. Schedule Card (daily Hello)
        scheduleCard.Children.Add(Label("每天触发时间（本地 24 小时制 HH:mm）"));
        at.Text=job.At;at.Width=130;at.HorizontalAlignment=HorizontalAlignment.Left;
        scheduleCard.Children.Add(at);
        scheduleBoxCard=Card(scheduleCard);
        body.Children.Add(scheduleBoxCard);

        // 4. Relay Card (dual account)
        accounts=new RelayAccounts(win,relayCard,job.Relay);
        relayBoxCard=Card(relayCard);
        body.Children.Add(relayBoxCard);

        // 5. Name, Priority & Model Card
        namePrioRow.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(2.2,GridUnitType.Star)});
        namePrioRow.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(10)});
        namePrioRow.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
        var nameCol=new StackPanel();
        nameCol.Children.Add(Label("任务名称（留空自动生成）"));
        name.Text=job.Name;name.MaxLength=48;nameCol.Children.Add(name);
        namePrioRow.Children.Add(nameCol);
        var prioCol=new StackPanel();
        var prioLabel=Label("优先级（1–99）");
        prioLabel.ToolTip="数字越小越优先，同级可并发";
        prioCol.Children.Add(prioLabel);
        priority.Text=job.Priority.ToString();priority.ToolTip="1–99，数字越小越优先，同级可并发";prioCol.Children.Add(priority);
        Grid.SetColumn(prioCol,2);namePrioRow.Children.Add(prioCol);
        metaCard.Children.Add(namePrioRow);
        choice=new ModelChoice(win,connection,job.Model,job.Effort);
        metaCard.Children.Add(choice.View);
        body.Children.Add(Card(metaCard,new Thickness(0)));

        LoadProjects();
        RenderFiles();

        kind.SelectionChanged+=(s,e)=>Update();
        kind.SelectedIndex=Math.Max(0,types.IndexOf(job.Kind));

        ok.Click+=(s,e)=>{
            string k=types[kind.SelectedIndex];
            bool hello=k=="full" || k=="daily";
            bool dual=k=="relay";
            if(dual && (unlockRelay==null || !unlockRelay(win))) return;
            bool isNew=k=="newchat";
            bool sends=k=="prompt" || k=="resume" || dual || isNew;
            int n=1;Guid id=Guid.Empty;DateTime tm;
            var picked=picker.Selected;
            if(!dual && !choice.Valid) {error.Text="请等待加载并选择可用的模型和推理强度。";return;}
            if(!hello && !isNew && (!Guid.TryParse(picker.Target,out id) || id==Guid.Empty)) {error.Text="请在左侧选择目标对话。";return;}
            if(isNew && currentCwd!="" && !Directory.Exists(currentCwd)) {
                error.Text="请选择存在的工作目录，或选择「不使用项目」。";return;
            }
            if(isNew || k=="prompt") {
                string missing=Attachments.Missing(attachedFiles);
                if(missing!="") {error.Text="附件不存在："+Path.GetFileName(missing);return;}
            }
            RelayPlan plan=null;
            if(dual) {
                plan=new RelayPlan();
                error.Text=accounts.Apply(plan);
                if(error.Text!="") return;
            }
            if(job.StopRule!=null && (job.Thread!=id.ToString() || job.Kind!=k)) {
                error.Text="请先移除定时停止规则，再更改任务类型或目标对话。";return;
            }
            if(!hello && (!int.TryParse(priority.Text,out n)||n<1||n>99)) {error.Text="优先级应为 1 到 99 的整数。";return;}
            if(sends && String.IsNullOrWhiteSpace(text.Text)) {error.Text="请填写提示词。";return;}
            if(k=="daily" && !DateTime.TryParseExact(at.Text.Trim(),"HH:mm",CultureInfo.InvariantCulture,DateTimeStyles.None,out tm)) {
                error.Text="请使用 24 小时制，例如 07:30。";return;
            }
            string title=name.Text.Trim();
            if(title=="" && isNew) {
                var sel=projectBox.SelectedItem as ProjectOption;
                string prefix=currentCwd==""?"":sel!=null && sel.Name!=""?sel.Name:Path.GetFileName(currentCwd.TrimEnd('\\','/'));
                string snippet=Json.Short(text.Text,28);
                title=Json.Short(String.IsNullOrEmpty(prefix)?snippet:prefix+" · "+snippet,48);
            }
            if(title=="" && !hello && !isNew && picked!=null) title=Json.Short(picked.Title,48);
            if(title=="") title=hello?"自动 Hello":dual?"双账号接力":isNew?"新建对话":k=="goal"?"Goal 续跑":k=="resume"?"普通对话续跑":"发送提示词";
            var target=isNew || id==Guid.Empty?"":id.ToString();
            if(dual && job.Thread==target && plan.SameSettings(job.Relay)) {
                plan.Account=job.Relay.Account;plan.FirstWait=job.Relay.FirstWait;plan.SecondWait=job.Relay.SecondWait;
            }
            Result=new Job {Id=job.Id,Name=title,Kind=k,Thread=target,Priority=n,Relay=plan,
                Cwd=isNew?currentCwd:"",
                Files=(isNew || k=="prompt")?new List<string>(attachedFiles):new List<string>(),
                ContinueOnLimit=(k=="prompt" || isNew) && continueOnLimit.IsChecked==true,
                At=k=="daily"?at.Text.Trim():"08:00",Text=sends?text.Text.Trim():"",
                Model=dual?"":choice.Model,Effort=dual?"":choice.Effort};
            if(Result.Thread==job.Thread && Result.Kind==job.Kind) Result.Evidence=job.Evidence;
            Result.Arm(DateTime.Now);
            if(enabled.IsChecked!=true) {Result.Enabled=false;Result.Status="未启用";}
            Result.StopRule=job.StopRule;
            if(Result.StopRule!=null && (Result.StopRule.Phase!=StopPhase.Scheduled || Result.StopRule.At<=Json.Now)) {
                Result.Enabled=false;Result.Status=job.Status;Result.ReviewRequired=job.ReviewRequired;
            }
            win.DialogResult=true;
        };
    }

    void LoadProjects() {
        bindingProjects=true;
        projectOptions.Clear();
        try {projectOptions.AddRange(Sidebar.Read().Projects());} catch {}
        if(!String.IsNullOrWhiteSpace(currentCwd) &&
            !projectOptions.Any(p=>RelayPlan.SamePath(p.Path,currentCwd))) {
            string leaf=Path.GetFileName(currentCwd.TrimEnd('\\','/'));
            projectOptions.Insert(0,new ProjectOption{Name=String.IsNullOrEmpty(leaf)?currentCwd:leaf,Path=currentCwd});
        }
        projectOptions.Insert(0,new ProjectOption{Name="不使用项目"});
        projectBox.ItemsSource=null;
        projectBox.ItemsSource=projectOptions;
        int match=String.IsNullOrWhiteSpace(currentCwd)?0:projectOptions.FindIndex(p=>RelayPlan.SamePath(p.Path,currentCwd));
        projectBox.SelectedIndex=Math.Max(0,match);
        currentCwd=projectOptions[projectBox.SelectedIndex].Path;
        bindingProjects=false;
        UpdateCwdHint();
    }

    void BrowseProjectFolder() {
        using(var dlg=new System.Windows.Forms.FolderBrowserDialog{Description="选择新建对话所在的项目目录",SelectedPath=Directory.Exists(currentCwd)?currentCwd:""}) {
            if(dlg.ShowDialog()!=System.Windows.Forms.DialogResult.OK || String.IsNullOrWhiteSpace(dlg.SelectedPath)) return;
            currentCwd=dlg.SelectedPath;
            LoadProjects();
        }
    }

    void UpdateCwdHint() {
        if(String.IsNullOrWhiteSpace(currentCwd)) {
            cwdHint.Text="启动时会为对话创建独立的本地工作目录。";
            cwdHint.Foreground=MainView.Brush("#6B7280");
        } else if(!Directory.Exists(currentCwd)) {
            cwdHint.Text="目录不存在："+currentCwd;
            cwdHint.Foreground=MainView.Brush("#DC2626");
        } else {
            cwdHint.Text="工作目录："+currentCwd;
            cwdHint.Foreground=MainView.Brush("#6B7280");
        }
        cwdHint.ToolTip=currentCwd==""?Worker.NewChatRoot:currentCwd;
    }

    bool AcceptFileDrag(DragEventArgs e) {
        if(attachBox.Visibility!=Visibility.Visible || !e.Data.GetDataPresent(DataFormats.FileDrop)) return false;
        e.Effects=e.AllowedEffects & DragDropEffects.Copy;
        e.Handled=true;
        return e.Effects==DragDropEffects.Copy;
    }

    void PreviewFileDrag(object sender,DragEventArgs e) {AcceptFileDrag(e);}

    void BrowseFiles() {
        var dlg=new OpenFileDialog{Title="选择要附带的文件或图片",Multiselect=true,CheckFileExists=true,
            Filter="所有支持的文件|*.*|图片文件 (*.png;*.jpg;*.jpeg;*.webp;*.gif)|*.png;*.jpg;*.jpeg;*.webp;*.gif|代码与文档 (*.md;*.txt;*.json;*.py;*.cs;*.ts;*.js;*.pdf;*.docx)|*.md;*.txt;*.json;*.py;*.cs;*.ts;*.js;*.pdf;*.docx"};
        if(dlg.ShowDialog(win)==true) AddFiles(dlg.FileNames);
    }

    void AddFiles(IEnumerable<string> paths) {
        foreach(string raw in paths) {
            if(String.IsNullOrWhiteSpace(raw) || !File.Exists(raw)) continue;
            string full=Path.GetFullPath(raw);
            if(!attachedFiles.Contains(full,StringComparer.OrdinalIgnoreCase)) attachedFiles.Add(full);
        }
        RenderFiles();
    }

    void RenderFiles() {
        fileChips.Children.Clear();
        clearFilesBtn.Visibility=attachedFiles.Count>0?Visibility.Visible:Visibility.Collapsed;
        attachHint.Text=attachedFiles.Count==0?"将文件拖到提示词或附件区":"已附带 "+attachedFiles.Count+" 个文件";
        fileChips.Visibility=attachedFiles.Count>0?Visibility.Visible:Visibility.Collapsed;
        foreach(string path in attachedFiles.ToList()) {
            string target=path;
            string kindTag=Attachments.KindLabel(target);
            string tagBg=kindTag=="图片"?"#FFF7ED":kindTag=="音频"?"#F5F3FF":kindTag=="文本"?"#ECFDF5":"#F3F4F6";
            string tagFg=kindTag=="图片"?"#C2410C":kindTag=="音频"?"#6D28D9":kindTag=="文本"?"#065F46":"#374151";
            string size="";
            try {if(File.Exists(target)) size=" · "+Attachments.FormatSize(new FileInfo(target).Length);} catch {}
            var row=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
            row.Children.Add(new Border{Background=MainView.Brush(tagBg),CornerRadius=new CornerRadius(4),Padding=new Thickness(5,1,5,1),Margin=new Thickness(0,0,6,0),
                Child=new TextBlock{Text=kindTag,FontSize=11,FontWeight=FontWeights.SemiBold,Foreground=MainView.Brush(tagFg)}});
            row.Children.Add(new TextBlock{Text=Json.Short(Path.GetFileName(target),26)+size,FontSize=12,Foreground=MainView.Brush("#1F2937"),VerticalAlignment=VerticalAlignment.Center});
            var del=new Button{Content="×",Padding=new Thickness(5,0,4,1),Margin=new Thickness(4,0,0,0),FontSize=13,Foreground=MainView.Brush("#9CA3AF"),
                Style=(Style)win.FindResource(typeof(Button)),ToolTip="移除此附件"};
            del.Click+=(s,e)=>{attachedFiles.Remove(target);RenderFiles();};
            row.Children.Add(del);
            fileChips.Children.Add(new Border{Background=Brushes.White,BorderBrush=MainView.Brush("#E5E7EB"),BorderThickness=new Thickness(1),
                CornerRadius=new CornerRadius(6),Padding=new Thickness(6,3,4,3),Margin=new Thickness(0,0,6,6),ToolTip=target,Child=row});
        }
    }

    void Update() {
        string k=types[kind.SelectedIndex];
        if(previous=="prompt") normalText=text.Text;
        else if(previous=="newchat") newChatText=text.Text;
        else if(previous=="resume") resumeText=text.Text;
        else if(previous=="relay") relayText=text.Text;
        previous=k;

        foreach(var pair in pills) {
            bool active=pair.Key==k;
            pair.Value.Background=MainView.Brush(active?"#FFFFFF":"Transparent");
            pair.Value.BorderBrush=MainView.Brush(active?"#E5E7EB":"Transparent");
            pair.Value.Foreground=MainView.Brush(active?"#EA580C":"#6B7280");
            pair.Value.FontWeight=active?FontWeights.SemiBold:FontWeights.Normal;
        }

        bool dual=k=="relay";
        bool isNew=k=="newchat";
        bool hello=k=="full" || k=="daily";
        bool two=k=="goal" || k=="prompt" || k=="resume" || dual;

        text.Text=dual?relayText:k=="resume"?resumeText:isNew?newChatText:normalText;
        promptLabel.Text=isNew?"首条提示词（发送至新建对话）":k=="resume" || dual?"续跑提示词（发送至原对话）":"提示词（发送至选定对话）";

        projectBoxCard.Visibility=isNew?Visibility.Visible:Visibility.Collapsed;
        promptBoxCard.Visibility=(k=="prompt" || k=="resume" || dual || isNew)?Visibility.Visible:Visibility.Collapsed;
        attachBox.Visibility=(isNew || k=="prompt")?Visibility.Visible:Visibility.Collapsed;
        promptBoxCard.AllowDrop=isNew || k=="prompt";
        continueOnLimit.Visibility=(isNew || k=="prompt")?Visibility.Visible:Visibility.Collapsed;
        scheduleBoxCard.Visibility=k=="daily"?Visibility.Visible:Visibility.Collapsed;
        relayBoxCard.Visibility=dual?Visibility.Visible:Visibility.Collapsed;
        namePrioRow.ColumnDefinitions[1].Width=hello?new GridLength(0):new GridLength(10);
        namePrioRow.ColumnDefinitions[2].Width=hello?new GridLength(0):new GridLength(1,GridUnitType.Star);
        namePrioRow.Children[1].Visibility=hello?Visibility.Collapsed:Visibility.Visible;
        choice.View.Visibility=dual?Visibility.Collapsed:Visibility.Visible;
        error.Text="";

        note.Text=isNew?"额度可用时新建 Codex 对话并发送提示词与附件。可以在项目中运行，也可以使用独立工作目录。":
                  k=="goal"?"只续跑因额度用尽而停止的已保存 Goal，手动暂停的目标不会启动。":
                  k=="prompt"?"额度可用时按优先级向选定对话发送提示词（不要求历史轮次为额度中断）。支持附带文件并在撞额度后自动续跑。":
                  k=="resume"?"监测正在执行或已因额度耗尽中断的普通对话，恢复后自动续跑；正常完成、手动停止或其他错误不会触发。":
                  dual?"选择左侧正在运行或因额度中断的普通对话，每次额度耗尽自动切换另一账号在原对话无缝接力。":
                  k=="full"?"固定最低优先级。检测到 5 小时剩余 100% 时新建对话发送 hello，同一窗口只触发一次。":
                  "固定最低优先级。每天到点新建对话发送 hello；额度不足时等到当天可用再发。";

        side.Width=two?new GridLength(1.08,GridUnitType.Star):new GridLength(0);
        pickerCard.Visibility=two?Visibility.Visible:Visibility.Collapsed;

        var area=SystemParameters.WorkArea;
        win.MinWidth=Math.Min(two?760:isNew?580:460,area.Width);
        win.MinHeight=Math.Min(two?520:isNew?500:380,area.Height);
        win.Width=Math.Min(dual?1060:two?950:isNew?660:520,area.Width);
        win.Height=Math.Min(dual?730:two?690:isNew?650:k=="daily"?490:450,area.Height);
        if(win.IsLoaded) {
            win.Left=Math.Max(area.Left,Math.Min(area.Right-win.Width,win.Owner.Left+(win.Owner.ActualWidth-win.Width)/2));
            win.Top=Math.Max(area.Top,Math.Min(area.Bottom-win.Height,win.Owner.Top+(win.Owner.ActualHeight-win.Height)/2));
        }
        if(two) picker.Start();
        if(dual) accounts.Start();
    }

    public Job Show() {win.ShowDialog();return Result;}
}
}
