using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PCOptimizer.Services;
namespace PCOptimizer;

public partial class SkinDialog : Window
{
    internal MessageBoxResult Answer { get; private set; }
    internal SkinDialog(Window? owner,string message,string caption,MessageBoxButton buttons,MessageBoxImage image,MessageBoxResult preferred)
    {
        var skin=owner is Windows.GadgetWindow ? SkinService.GadgetSkin : SkinService.Current;
        if (skin!=SkinService.Current) Resources=SkinService.BuildResources(skin,AppSettings.Current.Theme,AppSettings.Current.Accent);
        // the main window holds the colours chosen in Appearance (which can differ from the start-up skin): use the same ones
        else if((owner as MainWindow ?? Application.Current?.Windows.OfType<MainWindow>().FirstOrDefault()) is { } main)
            foreach(var key in main.Resources.Keys)
                if(main.Resources[key] is System.Windows.Media.Brush or CornerRadius or System.Windows.Media.FontFamily)Resources[key]=main.Resources[key];
        InitializeComponent();
        if(owner is { IsVisible:true, WindowState:not WindowState.Minimized }) Owner=owner;
        else {WindowStartupLocation=WindowStartupLocation.CenterScreen; ShowInTaskbar=true;}
        Title=Heading.Text=string.IsNullOrWhiteSpace(caption) ? "FusionDeck" : caption;
        Body.Text=message;
        BodyScroll.MaxHeight=Math.Clamp(SystemParameters.WorkArea.Height*.52,100,500);
        Width=Math.Min(520,SystemParameters.WorkArea.Width-30);
        Glyph.Text=image switch { MessageBoxImage.Warning=>"\uE7BA", MessageBoxImage.Error=>"\uEA39",MessageBoxImage.Question=>"\uE897",_=>"\uE946" };
        if(image is MessageBoxImage.Warning or MessageBoxImage.Error) Glyph.SetResourceReference(ForegroundProperty,"WarnBrush");
        Answer=buttons switch { MessageBoxButton.YesNo=>MessageBoxResult.No, MessageBoxButton.OK=>MessageBoxResult.OK,_=>MessageBoxResult.Cancel };
        void Add(string label, MessageBoxResult value,bool primary=false)
        {
            var b=new Button {Content=label,MinWidth=86,Margin=new Thickness(6,0,0,0),IsDefault=value==(preferred==MessageBoxResult.None ? Answer : preferred)};
            if(primary)b.SetResourceReference(StyleProperty,"Primary");
            b.Click+=(_,_)=>{Answer=value;Close();};
            Actions.Children.Add(b);
            if(b.IsDefault) Loaded+=(_,_)=>b.Focus();
        }
        if(buttons is MessageBoxButton.YesNo or MessageBoxButton.YesNoCancel) {
            Add("Yes",MessageBoxResult.Yes,true); Add("No",MessageBoxResult.No);
        } else Add("OK",MessageBoxResult.OK,true);
        if(buttons is MessageBoxButton.OKCancel or MessageBoxButton.YesNoCancel)Add("Cancel",MessageBoxResult.Cancel);
        PreviewKeyDown+=(_,e)=>{if(e.Key==Key.Escape){e.Handled=true;Close();}};
        Loaded+=(_,_)=>Helpers.Motion.Enter(Shell);
    }
    private void MoveDialog(object sender,MouseButtonEventArgs e){if(e.ButtonState==MouseButtonState.Pressed)DragMove();}
    private void Dismiss(object sender,RoutedEventArgs e)=>Close();
    public static MessageBoxResult Show(string message,string caption="",MessageBoxButton buttons=MessageBoxButton.OK,MessageBoxImage image=MessageBoxImage.None,MessageBoxResult preferred=MessageBoxResult.None)
        => Show(null,message,caption,buttons,image,preferred);
    public static MessageBoxResult Show(Window? owner,string message,string caption="",MessageBoxButton buttons=MessageBoxButton.OK,MessageBoxImage image=MessageBoxImage.None,MessageBoxResult preferred=MessageBoxResult.None)
    {
        var app=Application.Current;
        if(app==null || app.Dispatcher.HasShutdownStarted) return MessageBox.Show(message,caption,buttons,image,preferred);
        if(!app.Dispatcher.CheckAccess())return app.Dispatcher.Invoke(()=>Show(owner,message,caption,buttons,image,preferred));
        owner??=app.Windows.OfType<Window>().FirstOrDefault(w=>w.IsActive) ?? app.Windows.OfType<MainWindow>().FirstOrDefault(w=>w.IsVisible);
        var d=new SkinDialog(owner,message,caption,buttons,image,preferred);
        d.ShowDialog();
        return d.Answer;
    }
}