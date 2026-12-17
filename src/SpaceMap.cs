using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace CleanC {
public partial class MainWindowController {
    bool nested=true;
    readonly Dictionary<string,List<Entry>> mapLevels=new Dictionary<string,List<Entry>>(StringComparer.OrdinalIgnoreCase);
    static readonly string[] MapPalette={"#047857","#0F766E","#1F5F4B","#2C3E50","#065F46","#335C52"};
    static readonly string[] InsetPalette={"#059669","#0D9488","#2E7D5B","#3F5266","#087F5B","#476C63"};
    void Draw(){
        if(!ready||page!=6||mapData==null)return;
        map.Children.Clear();
        B("MapDepth").Content=nested?"双层地图":"单层地图";
        var data=mapData.Where(x=>x.Size>0).ToList();
        if(data.Count==0)return;
        var bounds=new Rect(0,0,map.ActualWidth,map.ActualHeight);
        LayoutTiles(data,0,data.Count,bounds,data.Sum(x=>x.Size),false,0);
    }
    void LayoutTiles(List<Entry> data,int first,int end,Rect box,long total,bool inset,int palette){
        if(first>=end||box.Width<4||box.Height<4)return;
        var item=data[first];
        if(end-first>1 && box.Width*box.Height>850 && Math.Max(box.Width,box.Height)>38){
            long bytes=0;
            for(int i=first;i<end;i++)bytes+=data[i].Size;
            int split=first+1;long part=item.Size;
            while(split<end-1&&part+data[split].Size/2.0<bytes/2.0)part+=data[split++].Size;
            double f=(double)part/bytes;
            var a=box;var b=box;
            if(box.Width>=box.Height){
                a.Width=box.Width*f;b.X+=a.Width;b.Width=Math.Max(0,box.Width-a.Width);
            }else{
                a.Height=box.Height*f;b.Y+=a.Height;b.Height=Math.Max(0,box.Height-a.Height);
            }
            LayoutTiles(data,first,split,a,total,inset,palette);
            LayoutTiles(data,split,end,b,total,inset,palette);
            return;
        }
        bool more=end-first>1;
        long size=more?data.GetRange(first,end-first).Sum(x=>x.Size):item.Size;
        string label=more?"其余 "+(end-first)+" 项":item.Name;
        string detail=Entry.Format(size)+"  ·  "+((double)size/total).ToString("P1");
        bool inner=nested&&!inset&&!more&&item.Folder&&box.Height>=116&&box.Width>=160;
        int n=(palette+first)%MapPalette.Length;
        var body=new StackPanel{Margin=new Thickness(7,4,7,3),VerticalAlignment=inner?VerticalAlignment.Top:VerticalAlignment.Center};
        if(box.Width>=40&&box.Height>=24){
            body.Children.Add(new TextBlock{Text=label,TextTrimming=TextTrimming.CharacterEllipsis,
                FontSize=inset?11.5:13,FontWeight=FontWeights.SemiBold,Foreground=Brushes.White});
            if(box.Width>=64&&box.Height>=48)body.Children.Add(new TextBlock{Text=detail,
                TextTrimming=TextTrimming.CharacterEllipsis,FontSize=11,Foreground=Brushes.White,Opacity=0.9});
        }
        string tooltip=more?string.Join("\n",data.Skip(first).Take(Math.Min(end-first,6)).Select(x=>x.Name+"   "+x.Display)):item.Path;
        var tile=new Border{Child=body,ClipToBounds=true,Width=Math.Max(1,box.Width-2),Height=Math.Max(1,box.Height-2),
            CornerRadius=new CornerRadius(inset?5:8),Background=Color((inset?InsetPalette:MapPalette)[n]),
            ToolTip=tooltip+"\n"+detail+"（占当前层的比例）\n"+
                (more?"这些小项目合并显示，点击在列表中定位。":(item.DirectoryDetail??item.Type)+"\n"+(item.Folder?"点击进入这个文件夹。":"点击在列表中查看文件详情。")),Cursor=Cursors.Hand};
        tile.MouseEnter+=(s,e)=>tile.Opacity=0.83;
        tile.MouseLeave+=(s,e)=>tile.Opacity=1;
        tile.MouseLeftButtonUp+=(s,e)=>{
            e.Handled=true;
            if(!more&&item.Folder){scan.Index.Visit(item);Navigate(6,item.Path);return;}
            if(inset)Navigate(6,Scanner.ParentOf(item.Path));
            recursive=false;search.Clear();Render();
            var target=children.FirstOrDefault(x=>x.Path==item.Path);
            if(target!=null){target.Open=!more;rows.SelectedItem=target;rows.ScrollIntoView(target);}
        };
        Canvas.SetLeft(tile,box.X+1);Canvas.SetTop(tile,box.Y+1);map.Children.Add(tile);
        if(!inner)return;
        List<Entry> sub;
        if(!mapLevels.TryGetValue(item.Path,out sub)){
            sub=scan.MapChildren(item.Path).Where(x=>x.Size>0).OrderByDescending(x=>x.Size).ToList();
            mapLevels[item.Path]=sub;
        }
        LayoutTiles(sub,0,sub.Count,new Rect(box.X+4,box.Y+43,box.Width-8,box.Height-47),item.Size,true,n);
    }
}
}
