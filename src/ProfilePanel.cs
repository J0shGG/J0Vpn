using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace J0Vpn {
public partial class PanelUI {
    void BindCatalog(){
        On("Clear",()=>{
            Show("ManageOverlay",true);
            Get<Grid>("Body").IsEnabled=false;
            Set("ManageTitle","Управление серверами","Manage servers");
            L("SelectedName").Text=servers.Count==0?T("Нет серверов","No servers"):servers[p.Selected].Name;
            int remote=Catalog.RemoteCount(p);
            L("CountInfo").Text=T("Из подписки — ","From subscription — ")+remote+T(". Вручную — ",". Manual — ")+(servers.Count-remote)+".";
            if(p.Selected<remote)L("CountInfo").Text+=T(" Удалённый сервер может вернуться при обновлении подписки."," A removed server may reappear on refresh.");
            Set("RemoveSelected","Удалить выбранный сервер","Remove selected server");
            Set("RemoveRemote","Удалить подписку и её серверы","Remove subscription and its servers");
            Set("RemoveAll","Удалить все серверы и подписку","Remove all servers and subscription");
            Set("Back","Закрыть","Close");
            Show("RemoveSelected",servers.Count>0);
            Show("RemoveRemote",!String.IsNullOrEmpty(p.Subscription));
            Show("RemoveAll",servers.Count>1||(!String.IsNullOrEmpty(p.Subscription)&&servers.Count>0));
            B("Back").Focus();
        });
        On("Back",CloseCatalog);
        On("RemoveSelected",()=>DeleteProfile(false,false));
        On("RemoveRemote",()=>DeleteProfile(true,false));
        On("RemoveAll",()=>DeleteProfile(false,true));
    }
    void CloseCatalog(){
        Show("ManageOverlay",false);
        Get<Grid>("Body").IsEnabled=true;
        B("Clear").Focus();
    }
    void DeleteProfile(bool subscription,bool all){
        string prompt=all?T("Удалить все серверы и ссылку на подписку?","Remove every server and the subscription URL?"):
            subscription?T("Удалить подписку? Серверы, добавленные вручную, останутся.","Remove this subscription? Manually added servers will stay."):
            T("Удалить выбранный сервер?","Remove the selected server?");
        if(MessageBox.Show(W,prompt,"J0Vpn",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        var next=Codec.Read<Preferences>(Codec.Write(p));
        var result=Catalog.Delete(next,servers,subscription,all);
        Store.Save("settings",next);
        latencies.Clear();p=next;servers=result;
        CloseCatalog();Translate();
    }
    void AcceptServers(List<Server> added,string url,bool refresh,int skipped){
        var next=Codec.Read<Preferences>(Codec.Write(p));
        var result=Catalog.Import(next,servers,added,url,refresh);
        Store.Save("settings",next);
        latencies.Clear();p=next;servers=result;CloseImport();Translate();
        Say(T("Серверов в списке — ","Servers in list — ")+result.Count+T(". Пропущено при импорте — ",". Skipped during import — ")+skipped+".");
    }
}
}
