using System.Windows;
using System.Windows.Controls;
using PCOptimizer.Services;
namespace PCOptimizer.Controls;
public sealed class Shortcuts:WrapPanel{
    public string Items {set{
        Children.Clear();
        foreach(var item in value.Split('|')){
            var pair=item.Split('=');
            var f=FeatureIndex.All.First(x=>x.Title==pair.Last());
            var btn=new Button{Content=pair[0],ToolTip=f.Where+" / "+f.Title,Margin=new Thickness(0,2,5,4),Padding=new Thickness(10,5,10,5)};
            Helpers.Icon.SetGlyph(btn,f.Title switch{
                "App focus" or "Automatic app profiles"=>"\uE773","Live app traffic"=>"\uE9D9","App bandwidth"=>"\uEC4A",
                "Download with a speed limit"=>"\uE896","Session reports"=>"\uE7FC","Game history"=>"\uE81C",
                "Battery history"=>"\uE83F","Power plan"=>"\uE945","Windows tweaks"=>"\uE713",
                "Keyboard effects"=>"\uE765","Manufacturer controls"=>"\uE772","Driver updates"=>"\uE895",
                "Large files"=>"\uEDA2","Duplicate files"=>"\uE8C8",_=>"\uE76C"
            });
            btn.MouseEnter+=(_,_)=>{
                if(!Helpers.Motion.Enabled||btn.Template?.FindName("glyph",btn) is not TextBlock icon)return;
                var move=new System.Windows.Media.TranslateTransform();
                icon.RenderTransform=move;
                move.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty,new System.Windows.Media.Animation.DoubleAnimation(0,-3,TimeSpan.FromMilliseconds(115)){AutoReverse=true});
            };
            btn.Click+=(_,_)=>{
                DependencyObject? node=this;
                while(node!=null){
                    if(node is UserControl view && view.GetType().Namespace=="PCOptimizer.Views"){
                        if((view is Views.PerformanceView && f.Page=="performance")||
                           (view is Views.NetworkView && f.Page=="network")||
                           (view is Views.AsusView && f.Page=="asus")){
                            Helpers.Jump.Within(view,f);
                            return;
                        }
                        break;
                    }
                    node=System.Windows.Media.VisualTreeHelper.GetParent(node);
                }
                Helpers.Jump.To(f);
            };
            Children.Add(btn);
        }
    }get=>"";}
}