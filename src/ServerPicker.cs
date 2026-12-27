using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace J0Vpn {
static class ServerLatency {
    // Only measure the endpoint. No proxy credentials, application data or TLS requests.
    internal static int Tcp(IPAddress address,int port,CancellationToken cancel){
        if(cancel.IsCancellationRequested)return -1;
        using(var client=new TcpClient(address.AddressFamily)){
            var watch=Stopwatch.StartNew();
            var pending=client.BeginConnect(address,port,null,null);
            using(var ready=pending.AsyncWaitHandle){
                if(WaitHandle.WaitAny(new[]{ready,cancel.WaitHandle},2000)!=0)return -1;
                client.EndConnect(pending);
                return Math.Max(1,(int)watch.ElapsedMilliseconds);
            }
        }
    }
    internal static int Measure(Server server,int family,int lookup,CancellationToken cancel){
        try{
            if(cancel.IsCancellationRequested)return -1;
            return MeasureAt(server,NetworkTarget.Resolve(server.Host,family,lookup),cancel);
        }catch(Exception){return -1;}
    }
    internal static int MeasureAt(Server server,IPAddress address,CancellationToken cancel){
        try{
            if(cancel.IsCancellationRequested)return -1;
            if(server.Protocol!="hysteria2")return Tcp(address,server.Port,cancel);
            using(var ping=new Ping()){
                var result=ping.Send(address,2000);
                return result.Status==IPStatus.Success?Math.Max(1,(int)result.RoundtripTime):-1;
            }
        }catch(Exception){return -1;}
    }
}

public partial class PanelUI {
    sealed class ServerRow : INotifyPropertyChanged {
        public int Index;
        public string Name {get;set;}
        public string Detail {get;set;}
        public string Ping {get;private set;}
        public event PropertyChangedEventHandler PropertyChanged;
        public void Update(string label){
            Ping=label;
            if(PropertyChanged!=null)PropertyChanged(this,new PropertyChangedEventArgs("Ping"));
        }
    }
    internal Func<Server,int,int,CancellationToken,int> measureLatency=ServerLatency.Measure;
    readonly Dictionary<int,int> latencies=new Dictionary<int,int>();
    ServerRow[] serverRows;
    CancellationTokenSource pingBatch;
    bool byPing;
    ListBox ServerList {get{return Get<ListBox>("ServerList");}}
    string PingText(int index){
        int ms;
        if(!latencies.TryGetValue(index,out ms))return "—";
        return ms<0?T("Нет ответа","No reply"):ms+T(" мс"," ms");
    }
    void ServerButton(){
        int count=servers.Count;
        L("ServerLabel").Text=count>0?T("Выбрать сервер","Choose server")+"  ·  "+count:T("Сервер","Server");
        B("Servers").Content=count==0?T("Добавить сервер","Add server"):p.Advanced?servers[p.Selected].ToString():servers[p.Selected].Name;
        B("Servers").Tag=count>0&&latencies.ContainsKey(p.Selected)?PingText(p.Selected):T("Список и пинг","List and ping");
        if(count==0)B("Servers").Tag="";
        B("Servers").ToolTip=T("Выбор сервера и проверка пинга","Choose a server and test latency");
    }
    void BindServers(){
        On("Servers",OpenServers);
        On("CancelServer",CloseServers);
        On("PickServer",ChooseServer);
        On("PingAll",()=>PingAll(false));
        On("PickBest",()=>PingAll(true));
        On("SortPing",()=>{byPing=!byPing;FilterServers();});
        X("ServerSearch").TextChanged+=(o,e)=>FilterServers();
        ServerList.SelectionChanged+=(o,e)=>B("PickServer").IsEnabled=ServerList.SelectedItem!=null;
        ServerList.MouseDoubleClick+=(o,e)=>{
            if(ItemsControl.ContainerFromElement(ServerList,e.OriginalSource as DependencyObject)!=null)ChooseServer();
        };
        ServerList.KeyDown+=(o,e)=>{if(e.Key==System.Windows.Input.Key.Enter){e.Handled=true;ChooseServer();}};
        W.Closed+=(o,e)=>{if(pingBatch!=null)pingBatch.Cancel();};
    }
    void OpenServers(){
        if(busy||session!=null)return;
        if(servers.Count==0){Open();return;}
        Set("ServerTitle","Выбор сервера","Choose a server");
        Set("PickBest","Выбрать лучший","Pick fastest");
        B("PickBest").ToolTip=T("Проверить все серверы и сохранить выбор с наименьшим пингом.","Test all servers and save the one with the lowest ping.");
        Set("PingPrivacy","Проверка идёт напрямую. Серверы увидят ваш IP. Для Hysteria 2 измеряется ICMP, для остальных — время подключения TCP.",
            "Tests contact servers directly and reveal your IP to them. Hysteria 2 uses ICMP. Other servers use TCP connect time.");
        Set("SearchHint","Поиск по названию или протоколу","Search by name or protocol");
        System.Windows.Automation.AutomationProperties.SetName(X("ServerSearch"),L("SearchHint").Text);
        Set("NoServers","Ничего не найдено","No matches");
        Set("PickServer","Выбрать","Select");Set("CancelServer","Отмена","Cancel");
        serverRows=servers.Select((s,i)=>new ServerRow{Index=i,Name=s.Name,Detail=(s.Protocol+" / "+s.Transport+" / "+s.Security).ToUpperInvariant()+"   ·   "+s.Port}).ToArray();
        foreach(var row in serverRows)row.Update(PingText(row.Index));
        Get<Grid>("Body").IsEnabled=false;Show("ServerOverlay",true);
        byPing=false;FilterServers();PingStatus();
        X("ServerSearch").Focus();
    }
    void FilterServers(){
        if(serverRows==null)return;
        var current=ServerList.SelectedItem as ServerRow??serverRows[p.Selected];
        string search=X("ServerSearch").Text.Trim();
        Show("SearchHint",X("ServerSearch").Text.Length==0);
        Set("SortPing",byPing?"По порядку":"По пингу ↑",byPing?"Original order":"By ping ↑");
        var rows=serverRows.Where(r=>(r.Name+" "+r.Detail).IndexOf(search,StringComparison.CurrentCultureIgnoreCase)>=0);
        if(byPing)rows=rows.OrderBy(r=>latencies.ContainsKey(r.Index)&&latencies[r.Index]>=0?latencies[r.Index]:Int32.MaxValue);
        ServerList.ItemsSource=rows.ToList();
        Show("NoServers",ServerList.Items.Count==0);
        ServerList.SelectedItem=current;
        B("PickServer").IsEnabled=ServerList.SelectedItem!=null;
        if(ServerList.SelectedItem!=null)ServerList.ScrollIntoView(current);
    }
    void CloseServers(){
        if(pingBatch!=null)pingBatch.Cancel();
        serverRows=null;ServerList.ItemsSource=null;X("ServerSearch").Clear();
        Show("ServerOverlay",false);Get<Grid>("Body").IsEnabled=true;
        ServerButton();B("Servers").Focus();
    }
    void ChooseServer(){
        SaveServer(ServerList.SelectedItem as ServerRow);
    }
    void SaveServer(ServerRow choice){
        if(choice==null||session!=null||busy)return;
        var next=Codec.Read<Preferences>(Codec.Write(p));
        next.Selected=choice.Index;
        Store.Save("settings",next);
        p=next;CloseServers();Refresh();Hint();
    }
    void PingStatus(){
        if(serverRows==null)return;
        bool active=pingBatch!=null;
        bool stopping=active&&pingBatch.IsCancellationRequested;
        Set("PingAll",active?(stopping?"Остановка…":"Остановить"):"Проверить пинг всех",
            active?(stopping?"Stopping…":"Stop"):"Ping all servers");
        B("PingAll").IsEnabled=!stopping;
        B("PickBest").IsEnabled=!active;
        B("SortPing").IsEnabled=!active&&latencies.Values.Any(ms=>ms>=0);
        L("PingProgress").Text=latencies.Count==0&&!active?T("Серверов · ","Servers · ")+servers.Count:
            T("Проверено ","Checked ")+latencies.Count+" / "+servers.Count+T("   ·   Ответили ","   ·   Replies ")+latencies.Values.Count(ms=>ms>=0);
    }
    async void PingAll(bool autoPick){
        if(serverRows==null||session!=null||busy)return;
        if(pingBatch!=null){pingBatch.Cancel();PingStatus();return;}
        using(var batch=new CancellationTokenSource()){
            pingBatch=batch;latencies.Clear();byPing=false;FilterServers();
            foreach(var row in serverRows)row.Update("…");
            PingStatus();
            // The UI thread owns both the queue and the score updates. Reuse one result for duplicate endpoints.
            var queue=new Queue<ServerRow[]>(serverRows.GroupBy(r=>new {servers[r.Index].Host,servers[r.Index].Port,icmp=servers[r.Index].Protocol=="hysteria2"}).Select(g=>g.ToArray()));
            try{
                await Task.WhenAll(Enumerable.Range(0,Math.Min(6,queue.Count)).Select(i=>PingWorker(queue,batch.Token)));
            }finally{
                pingBatch=null;
                if(serverRows!=null){
                    foreach(var row in serverRows)row.Update(PingText(row.Index));
                    PingStatus();
                }
            }
            if(!autoPick||batch.IsCancellationRequested||serverRows==null||exiting)return;
            var best=serverRows.Where(r=>latencies[r.Index]>=0)
                .OrderBy(r=>latencies[r.Index]).ThenByDescending(r=>r.Index==p.Selected).FirstOrDefault();
            if(best==null){
                Set("PingProgress","Ни один сервер не ответил","No servers replied");
                return;
            }
            SaveServer(best);
        }
    }
    async Task PingWorker(Queue<ServerRow[]> queue,CancellationToken cancel){
        int family=p.Family,lookup=p.Lookup;
        while(queue.Count>0&&!cancel.IsCancellationRequested){
            var group=queue.Dequeue();
            var target=servers[group[0].Index];
            int ms=await Task.Run(()=>measureLatency(target,family,lookup,cancel));
            if(cancel.IsCancellationRequested)return;
            foreach(var row in group){
                latencies[row.Index]=ms;
                row.Update(PingText(row.Index));
            }
            PingStatus();
        }
    }
}
}
