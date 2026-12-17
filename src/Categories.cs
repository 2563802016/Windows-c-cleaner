using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows.Controls;
using System.Windows.Input;

namespace CleanC {
public partial class MainWindowController {
    // Limit the tree to presentation. 'view' remains the exact filtered list for export and cleanup.
    readonly HashSet<string> expanded=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    readonly List<Entry> roots=new List<Entry>();
    ObservableCollection<Entry> visible;
    bool useTree {get{return page==0 || page==2 || page==3 || (page==1 && programMode==0);}}
    bool searching,cacheAscending;
    bool cacheAnalysis {get{return page==0 && trashFilter==3;}}
    bool appTree {get{return page==0 && !cacheAnalysis;}}
    string Category(Entry row){
        string t=row.Type??"";
        if(page==1){
            if(t=="商店应用")return "商店应用";
            if(t=="程序目录")return "其他程序目录";
            return row.Path.Length>1 && row.Path[1]==':' ? row.Path.Substring(0,1).ToUpperInvariant()+" 盘软件":"其他软件";
        }
        if(page==2){
            switch(t){
                case "Local":return "本地应用数据";
                case "Roaming":return "漫游应用数据";
                case "LocalLow":return "低权限应用数据";
                case "ProgramData":return "共享应用数据";
                case "Microsoft":return "Microsoft 应用数据";
                default:return t;
            }
        }
        if(page==3){
            switch(t){
                case "MP4":case "MKV":case "AVI":case "MOV":case "WEBM":case "WMV":case "WAV":case "FLAC":case "MP3":case "M4V":return "音视频";
                case "EXE":case "MSI":case "MSIX":case "CAB":case "MSU":return "安装包与程序";
                case "ZIP":case "RAR":case "7Z":case "GZ":case "TAR":return "压缩包";
                case "ISO":case "VHD":case "VHDX":case "VMDK":case "WIM":return "镜像与虚拟磁盘";
                case "DB":case "SQLITE":case "MDF":case "LDF":case "BAK":return "数据库与备份";
                case "DMP":case "LOG":case "TMP":case "CACHE":return "日志与临时文件";
                default:return "其他大文件";
            }
        }
        if(cacheAnalysis){
            // Selectable rows share their app entry, locked rows carry the report type directly.
            switch(row.Purpose??row.Type){
                case "图形和游戏缓存":case "软件和插件下载缓存":return "软件和系统缓存";
                case "网页内容缓存":case "网页脚本缓存":case "图标和缩略图":return "网页缓存和缩略图";
                case "账号和登录信息":case "网站数据和离线内容":case "个人文件和存档":return "个人数据";
                default:return "其他文件";
            }
        }
        return row.OwnerLabel??row.Name;
    }
    int CategoryIcon(string category){
        switch(category){
            case "软件和系统缓存":case "应用缓存":return 1;
            case "个人数据":return 8;
            case "网页缓存和缩略图":return 3;
            case "其他文件":return 7;
            case "日志与崩溃记录":return 3;
            case "更新与旧版本":return 4;
            case "临时文件与未完成下载":return 0;
            case "受保护的内容":return 8;
            case "待核对数据":return 7;
            default:return page==1?4:page==3?9:5;
        }
    }
    List<Entry> BySize(IEnumerable<Entry> items){
        return (ascending?items.OrderBy(e=>e.Size):items.OrderByDescending(e=>e.Size)).ToList();
    }
    Entry Branch(string label,string id,List<Entry> items,int depth){
        bool protectedSummary=!cacheAnalysis && items.All(e=>e.IsProtected);
        long occupied=items.Where(e=>e.Size>0).Sum(e=>e.Size);
        long total=appTree?items.Sum(e=>e.SelectableBytes):occupied;
        // Protected overview paths may contain other entries, so their sizes are never added.
        bool unknown=appTree?!items.Any(e=>e.PathSelectable):protectedSummary || items.All(e=>e.Size<0) || page==1;
        string type=items.Count.ToString("N0")+" 项";
        var node=new Entry(label,"",unknown?-1:total,type,"",CategoryIcon(label),false){
            Compact=appTree,MatchedBytes=occupied,BranchKey=id,TreeLevel=depth,Open=(!appTree&&searching)||expanded.Contains(id),Children=new List<Entry>(),
            Limit=cacheAnalysis||searching?int.MaxValue:20,
            AppIcon=!appTree?null:items.Select(e=>e.AppIcon).FirstOrDefault(i=>i!=null)
        };
        if(appTree)items=items.OrderByDescending(e=>e.Type.Contains("旧版"))
            .ThenByDescending(e=>e.WindowsItem).ThenByDescending(e=>e.Size).ToList();
        if(cacheAnalysis){
            node.CacheMatch=true;
            node.Type=items.Sum(e=>e.Evidence.Count).ToString("N0")+" 个文件";
            int selectable=items.Count(e=>e.PathSelectable);
            long bytes=items.Where(e=>e.PathSelectable).Sum(e=>e.Size);
            node.SelectableLabel="可勾选 "+selectable.ToString("N0")+" 项（"+Entry.Format(bytes)+"）";
            node.LockedLabel="已锁定 "+(items.Count-selectable).ToString("N0")+" 项（"+Entry.Format(occupied-bytes)+"）";
            node.Note=node.SelectableLabel+"  ·  "+node.LockedLabel;
            // Each cache category fills its own track. Keep tiny nonzero segments visible.
            node.Bar=bytes==0?0:bytes==occupied?96:Math.Max(2,Math.Min(94,96.0*bytes/occupied));
        }else{
            var labels=items.OrderByDescending(e=>e.ListBytes).Select(e=>appTree?e.Type:e.Name)
                .Where(s=>s!=label).Distinct(StringComparer.OrdinalIgnoreCase).Take(4).ToList();
            node.Note=labels.Count==0?"点击查看子项":string.Join("、",labels.Take(3))+(labels.Count>3?" 等":"");
        }
        if(appTree){
            node.SummaryParts=items.SelectMany(e=>e.Group?e.Parts.AsEnumerable():new[]{e}).Where(e=>e.CanClean).Distinct().ToList();
        }
        foreach(var item in items)item.TreeLevel=depth+1;
        node.Children.AddRange(items);
        return node;
    }
    IEnumerable<Entry> Contents(IEnumerable<Entry> nodes){
        foreach(var e in nodes){
            yield return e;
            if(e.IsBranch && e.Open)foreach(var child in ChildrenOf(e,0))yield return child;
        }
    }
    IEnumerable<Entry> ChildrenOf(Entry parent,int start){
        foreach(var e in Contents(parent.Children.Take(parent.Limit).Skip(start)))yield return e;
        int left=parent.Children.Count-parent.Limit;
        if(left>0)yield return new Entry("再显示 "+Math.Min(20,left)+" 项","",0,"剩余 "+left+" 项",
            parent.Name+" · 搜索可直接查找全部子项",5,false){
            MoreFor=parent,TreeLevel=parent.TreeLevel+1,BranchKey=parent.BranchKey+"/more"
        };
    }
    void BindRows(string query, bool keepProgramRows){
        var previous = keepProgramRows ? roots.ToDictionary(n=>n.BranchKey) : null;
        roots.Clear();
        searching=query.Length>0;
        Show("ToggleTree",useTree && view.Count>0);
        if(!useTree){
            foreach(var e in view)e.TreeLevel=0;
            visible=null;rows.ItemsSource=view;
            if(view.Count>0)rows.ScrollIntoView(view[0]);
            return;
        }
        string prefix=page+"/"+(page==0?trashFilter:0)+"/";
        var branches=view.GroupBy(Category,StringComparer.OrdinalIgnoreCase).Select(g=>Branch(g.Key,prefix+g.Key,g.ToList(),0)).ToList();
        if(cacheAnalysis)roots.AddRange(branches.OrderBy(n=>cacheAscending?n.Size:-n.Size));
        else if(searching&&rankRows)roots.AddRange(branches);
        else roots.AddRange(BySize(branches).OrderBy(n=>n.Size<0?1:0));
        if(!cacheAnalysis && roots.Count>0){
            double max=Math.Max(1,roots.Max(x=>x.Size));
            foreach(var node in roots)node.Bar=node.Size<=0?0:Math.Max(3,96*node.Size/max);
        }
        T("CountText").Text=roots.Count+(appTree?" 组":" 类");
        if(previous!=null && visible!=null){
            foreach(var node in roots){
                Entry old;
                if(!previous.TryGetValue(node.BranchKey,out old))continue;
                node.Limit=old.Limit;
                node.Open=old.Open;
            }
            // Keep the bound collection and scroll position while patching the grouped rows.
            int i=0;
            foreach(var item in Contents(roots)){
                if(i==visible.Count)visible.Add(item);
                else if(visible[i]!=item)visible[i]=item;
                i++;
            }
            while(visible.Count>i)visible.RemoveAt(visible.Count-1);
        }else{
            visible=new ObservableCollection<Entry>(Contents(roots));
            rows.ItemsSource=visible;
            if(visible.Count>0)rows.ScrollIntoView(visible[0]);
        }
        UpdateTreeButton();
    }
    bool ShouldExpandAll {get{return cacheAnalysis?roots.Any(r=>!r.Open):!roots.Any(r=>r.Open);}}
    void UpdateTreeButton(){
        bool open=ShouldExpandAll;
        B("ToggleTree").Content=open?"全部展开":"全部收起";
        B("ToggleTree").ToolTip=open?"展开当前列表的所有分组，一次显示全部项目。":"收起所有分组，保留已有的勾选。";
    }
    void SetExpanded(Entry item,bool open){
        item.Open=open;
        if(!open && !searching && !cacheAnalysis)item.Limit=20;
        if(searching)return;
        if(open)expanded.Add(item.BranchKey);else expanded.Remove(item.BranchKey);
    }
    void ToggleBranch(Entry item){
        if(!item.IsBranch || visible==null)return;
        int pos=visible.IndexOf(item);
        if(pos<0)return;
        if(item.MoreFor!=null){
            var parent=item.MoreFor;
            int old=parent.Limit;
            parent.Limit+=20;
            parent.RefreshBulkSelection();
            visible.RemoveAt(pos);
            foreach(var e in ChildrenOf(parent,old))visible.Insert(pos++,e);
            return;
        }
        SetExpanded(item,!item.Open);
        int start=pos+1;
        if(item.Open){
            foreach(var e in ChildrenOf(item,0))visible.Insert(start++,e);
        }else{
            while(start<visible.Count && visible[start].TreeLevel>item.TreeLevel)visible.RemoveAt(start);
        }
        UpdateTreeButton();
    }
    void ToggleBulkSelection(Entry app,string action){
        if(!ready || cleaning || !appTree || !roots.Contains(app) || !app.ShowBulkSelection)return;
        // Children already reflect the active filter. Include matches beyond the visible batch.
        bool manual=action=="selectManual", optional=action=="selectOptional";
        bool mark=!(manual?app.AllManualMarked:optional?app.AllOptionalMarked:app.AllMarked);
        foreach(var location in app.Children.Where(e=>e.IsLocation && e.PathSelectable)){
            if(optional){
                if(!location.HasOptionalParts)continue;
                // A single path may also contain recommended files. Leave their state intact.
                foreach(var part in location.Parts.Where(p=>!p.Rule.Auto))part.Chosen=mark;
                location.RefreshSelection();
            }else if(!manual || location.ManualPath)location.Selection=mark;
        }
        UpdateSelectionSummary();
    }
    void ToggleAll(){
        if(!ready || !useTree)return;
        bool open=ShouldExpandAll;
        foreach(var node in roots){
            SetExpanded(node,open);
            if(open){node.Limit=int.MaxValue;node.RefreshBulkSelection();}
            foreach(var child in node.Children.Where(e=>e.IsBranch)){
                SetExpanded(child,open);
                if(open)child.Limit=int.MaxValue;
            }
        }
        visible=new ObservableCollection<Entry>(Contents(roots));
        rows.ItemsSource=visible;
        if(visible.Count>0)rows.ScrollIntoView(visible[0]);
        UpdateTreeButton();
    }
    void KeyOnTree(object sender,KeyEventArgs e){
        if(!useTree || e.OriginalSource is Button)return;
        var item=rows.SelectedItem as Entry;
        if(item==null || !item.IsBranch)return;
        if(e.Key==Key.Enter || e.Key==Key.Left || e.Key==Key.Right){
            if(e.Key==Key.Enter || item.Open==(e.Key==Key.Left))ToggleBranch(item);
            e.Handled=true;
        }
    }
}
}
