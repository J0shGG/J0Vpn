using System;
using System.Collections.Generic;
namespace J0Vpn {
static class Messages {
    static Dictionary<string,string> en=new Dictionary<string,string> {
        {"Нужна полная ссылка vless:// с идентификатором, сервером и портом.","Enter a full vless:// link with an ID, server and port."},
        {"Проверьте идентификатор VLESS.","Check your VLESS identifier."},
        {"Транспорт VLESS не поддерживается.","This VLESS transport is not supported."},
        {"Поддерживаются ссылки с TLS или REALITY. Проверьте параметр security.","Only TLS or REALITY is supported. Check the security parameter."},
        {"В ссылке REALITY не хватает pbk или sni.","The REALITY link is missing pbk or sni."},
        {"Профиль содержит дополнительные параметры транспорта, которые пока не поддерживаются.","This transport uses unsupported extra parameters."},
        {"Содержимое подписки превышает 2 МБ.","Subscription exceeds 2 MB."},
        {"В списке больше 500 серверов. Импортируйте нужные ссылки отдельно.","More than 500 servers. Import individual links instead."},
        {"Нет доступных ссылок VLESS. Нужен текстовый список или Base64. Закрытые форматы Happ и JSON не поддерживаются.","No supported VLESS links found. Use plain text or Base64. Proprietary Happ and JSON formats are not supported."},
        {"Выберите хотя бы одно приложение.","Select at least one application."},
        {"Введите HTTPS-ссылку на подписку.","Enter an HTTPS subscription URL."},
        {"Подписка превышает 2 МБ.","Subscription exceeds 2 MB."},
        {"Уже включён прокси Windows. Отключите его в Happ или в параметрах Windows перед подключением.","A Windows proxy is already active. Turn it off in Happ or Windows Settings first."},
        {"Не удалось создать группу процессов.","Could not create a process group."},
        {"Не удалось включить автоматическую остановку ядра.","Could not enable automatic core shutdown."},
        {"Ядро не запустилось. Проверьте параметры ссылки VLESS и локальный порт.","Core failed to start. Check the VLESS link and local port."},
        {"Запуск TUN отменён или заблокирован Windows.","Windows cancelled or blocked the TUN request."},
        {"Не удалось запустить TUN. Отключите другие VPN и проверьте права администратора.","Could not start TUN. Disconnect other VPNs and check administrator access."},
        {"Локальный порт занят. Выберите другой порт.","Local port in use. Choose another port."},
        {"Не удалось определить адрес сервера.","Could not resolve the server address."},
    };
    public static string Text(Notice n,bool english){
        string v;
        if(!english)return n.Message;
        return n.English??(en.TryGetValue(n.Message,out v)?v:"The operation failed. Check your settings.");
    }
}
}


