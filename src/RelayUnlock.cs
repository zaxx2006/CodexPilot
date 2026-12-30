using System;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace CodexPilot {
internal static class RelayUnlock {
    public const string Required="双账号接力等待解锁";
    public const string PaymentInstructions="为创作者支持1元可解锁功能，转账之后将截图发送到1579222504@qq.com。会及时返回密码";
    static readonly byte[] Salt=Convert.FromBase64String("qvAJQQs1ySA69NHCATDOSw==");
    static readonly byte[] Verifier=Convert.FromBase64String("laKOIMVJsyHLNEuqosPVKy0qs4YwnZBjgia36jkhDjw=");
    static readonly byte[] Purpose=Encoding.UTF8.GetBytes("CodexPilot.RelayUnlock.v1");

    static bool Matches(byte[] key) {
        if(key.Length!=32) return false;
        using(var sha=SHA256.Create()) {
            var digest=sha.ComputeHash(key);
            int different=0;
            for(int i=0;i<Verifier.Length;i++) different|=digest[i]^Verifier[i];
            return different==0;
        }
    }

    public static string CreateToken(string password) {
        if(password==null || password.Length!=8) return null;
        using(var derive=new Rfc2898DeriveBytes(password,Salt,600000,HashAlgorithmName.SHA256)) {
            byte[] key=derive.GetBytes(32);
            try {
                return Matches(key)?Convert.ToBase64String(ProtectedData.Protect(key,Purpose,DataProtectionScope.CurrentUser)):null;
            } finally {Array.Clear(key,0,key.Length);}
        }
    }

    public static bool IsUnlocked(string token) {
        if(String.IsNullOrEmpty(token)) return false;
        try {
            var key=ProtectedData.Unprotect(Convert.FromBase64String(token),Purpose,DataProtectionScope.CurrentUser);
            try {return Matches(key);}
            finally {Array.Clear(key,0,key.Length);}
        } catch(FormatException) {return false;}
        catch(CryptographicException) {return false;}
    }

    internal static BitmapSource ReadPaymentImage() {
        using(var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("RelayPayment.jpg")) {
            var frame=BitmapFrame.Create(stream,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad);
            frame.Freeze();return frame;
        }
    }

    public static string Show(Window owner) {
        var area=SystemParameters.WorkArea;
        var dialog=new Window{Owner=owner,Title="解锁双账号接力",WindowStartupLocation=WindowStartupLocation.CenterOwner,
            Width=Math.Min(430,area.Width),MaxHeight=area.Height,SizeToContent=SizeToContent.Height,ResizeMode=ResizeMode.NoResize};
        MainView.ApplyTheme(dialog,owner);
        var content=new StackPanel{Margin=new Thickness(20)};
        var image=new Image{Source=ReadPaymentImage(),Stretch=Stretch.Uniform,Height=Math.Min(402,area.Height*.52),
            Margin=new Thickness(0,0,0,12)};
        System.Windows.Automation.AutomationProperties.SetName(image,"支付宝收款码");
        content.Children.Add(image);
        content.Children.Add(new TextBox{Text=PaymentInstructions,IsReadOnly=true,BorderThickness=new Thickness(0),
            Background=Brushes.Transparent,Padding=new Thickness(0),TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,12)});
        var password=new PasswordBox{MaxLength=64,Padding=new Thickness(9,6,9,6)};
        content.Children.Add(new Label{Content="解锁密码",Target=password,Padding=new Thickness(0,0,0,5)});
        content.Children.Add(password);
        var message=new TextBlock{Foreground=MainView.Brush("#B91C1C"),Margin=new Thickness(0,6,0,0)};
        content.Children.Add(message);
        var buttons=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,10,0,0)};
        buttons.Children.Add(new Button{Content="取消",IsCancel=true,Style=(Style)dialog.FindResource("Secondary"),Margin=new Thickness(0,0,8,0)});
        var submit=new Button{Content="解锁",IsDefault=true,Style=(Style)dialog.FindResource("Primary")};
        buttons.Children.Add(submit);content.Children.Add(buttons);
        dialog.Content=new ScrollViewer{Content=content,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        bool closed=false;
        string token=null;
        dialog.Closed+=(s,e)=>closed=true;
        dialog.Loaded+=(s,e)=>password.Focus();
        submit.Click+=async(s,e)=>{
            if(!submit.IsEnabled) return;
            string entered=password.Password;
            password.Password="";
            submit.IsEnabled=password.IsEnabled=false;
            message.Text="正在验证…";
            try {
                var verified=await Task.Run(()=>CreateToken(entered));
                if(closed) return;
                if(verified!=null) {token=verified;dialog.DialogResult=true;return;}
                message.Text="密码不正确，请重试。";
            } catch(CryptographicException) {
                if(!closed) message.Text="Windows 无法保护解锁凭据，请重试。";
            } finally {
                entered=null;
                if(!closed) {submit.IsEnabled=password.IsEnabled=true;password.Focus();}
            }
        };
        return dialog.ShowDialog()==true?token:null;
    }
}
}
