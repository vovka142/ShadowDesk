using System.Runtime.InteropServices;
using System;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Linq;
using System.Web.Script.Serialization;
using System.Security.Cryptography;
using System.Net;
using System.Windows.Forms;
using System.Drawing;
using System.Globalization;
using Row=System.Collections.Generic.Dictionary<string,object>;

namespace ShadowDesk {
internal sealed class GlpiSettings {
    public bool WinHttp {get;set;}
    public bool Modern {get;set;}
    public string Url {get;set;}
    public string User {get;set;}
    public string App {get;set;}
    static readonly string PathName=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"ShadowDesk","glpi.dat");
    static readonly byte[] Salt=Encoding.UTF8.GetBytes("ShadowDesk.GLPI.1");
    public static string Normalize(string input) {
        Uri u;
        if(!Uri.TryCreate(input.Trim(),UriKind.Absolute,out u)||u.Scheme!="https"||
            u.UserInfo!=""||u.Query!=""||u.Fragment!=""||u.Host.Length==0)
            throw new Exception("Укажите HTTPS-адрес GLPI без параметров и данных входа.");
        string s=u.AbsoluteUri.TrimEnd('/');
        if(s.EndsWith("/apirest.php",StringComparison.OrdinalIgnoreCase))s=s.Substring(0,s.Length-12);
        s=Regex.Replace(s,@"/api\.php(/v2\.3)?$","",RegexOptions.IgnoreCase);
        if(s.IndexOf("/api.php/",StringComparison.OrdinalIgnoreCase)>=0)throw new Exception("Поддерживается API V2.3.");
        return s.TrimEnd('/');
    }
    public static GlpiSettings Load(){
        if(!File.Exists(PathName))return null;
        byte[] raw=ProtectedData.Unprotect(Convert.FromBase64String(File.ReadAllText(PathName)),Salt,DataProtectionScope.CurrentUser);
        try{return new JavaScriptSerializer().Deserialize<GlpiSettings>(Encoding.UTF8.GetString(raw));}
        finally{Array.Clear(raw,0,raw.Length);}
    }
    public void Save(){
        Directory.CreateDirectory(Path.GetDirectoryName(PathName));
        byte[] raw=Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(this));
        try{AtomicFile.Save(PathName,Convert.ToBase64String(ProtectedData.Protect(raw,Salt,DataProtectionScope.CurrentUser)));}
        finally{Array.Clear(raw,0,raw.Length);}
    }
    public static void Forget(){File.Delete(PathName);}
}

internal class GlpiApi {
    readonly GlpiSettings cfg;
    bool V2 {get{return cfg!=null&&cfg.Modern;}}
    static string Route(string type){
        switch(type){
            case "Ticket":return "Assistance/Ticket";
            case "User":case "Group":return "Administration/"+type;
            case "Computer":return "Assets/Computer";
            default:return type;
        }
    }
    public string Login(string client,string secret,string login,string password){
        string range;
        string form="grant_type=password&scope=api&client_id="+WebUtility.UrlEncode(client)+"&client_secret="+WebUtility.UrlEncode(secret)+
            "&username="+WebUtility.UrlEncode(login)+"&password="+WebUtility.UrlEncode(password);
        string raw=Send("token",form,out range);
        string token;
        try{token=Field(json.DeserializeObject(raw) as Row,"access_token");}
        catch{throw new Exception("Вход OAuth · POST /api.php/token. Ответ не в формате JSON. Проверьте адрес и SSO.");}
        if(String.IsNullOrEmpty(token))throw new Exception("GLPI не вернул access_token.");
        return token;
    }
    string session;
    readonly JavaScriptSerializer json=new JavaScriptSerializer {MaxJsonLength=16777216};
    public GlpiApi(GlpiSettings settings){cfg=settings;}
    public static string Field(Row row,string key){
        object v;
        return row!=null&&row.TryGetValue(key,out v)?Convert.ToString(v):"";
    }
    public static int Number(Row row,string key){int n;return Int32.TryParse(Field(row,key),out n)?n:0;}
    public static string Plain(string text){
        return WebUtility.HtmlDecode(Regex.Replace(Regex.Replace(text??"",@"(?i)<(?:br\s*/?|/p|/div)>","\r\n"),"<[^>]*>","")).Trim();
    }
    public static string Csv(string s){
        s=(s??"").Replace("\r"," ").Replace("\n"," ").Replace("\t"," ");
        if(Regex.IsMatch(s,@"^[\s\p{Cf}]*[=+@-]"))s="'"+s;
        return "\""+s.Replace("\"","\"\"")+"\"";
    }
    internal static string HttpError(int code,bool token) {
        if(code>=300&&code<400)return "HTTP "+code+". Перенаправление остановлено. Проверьте конечный адрес API.";
        string hint=code==407?"Прокси требует входа.":
            code==404?"Проверьте адрес и версию API.":
            code==403?"Доступ запрещён. Проверьте правила сервера и права профиля.":
            code==429?"Слишком много запросов. Повторите позже.":
            code>=500?"Ошибка сервера или шлюза GLPI.":
            token&&(code==400||code==401)?"Проверьте тип Password, область api, данные клиента и логин GLPI.":
            code==401?"Проверьте токен и срок его действия.":"Проверьте настройки API и обязательные поля.";
        return "HTTP "+code+". "+hint;
    }
    internal static string TransportError(Exception error){
        var web=error as WebException;
        var cause=error.GetBaseException();
        var socket=cause as System.Net.Sockets.SocketException;
        string label=web==null?error.GetType().Name:web.Status.ToString();
        if(socket!=null)label+=" / "+socket.SocketErrorCode+" ("+socket.NativeErrorCode+")";
        else if(cause!=error)label+=" / "+cause.GetType().Name;
        var site=cause.TargetSite;
        if(site!=null&&site.DeclaringType!=null)label+=" · "+site.DeclaringType.Name+"."+site.Name;
        return label+" · 0x"+cause.HResult.ToString("X8");
    }
    internal virtual string Send(string endpoint,string payload,out string range){
        string stage=endpoint=="token"?"Вход OAuth":endpoint=="initSession"?"Вход V1":
            endpoint=="killSession"?"Завершение сеанса":payload==null?"Чтение GLPI":"Запись GLPI";
        string path=(V2?(endpoint=="token"?"/api.php/":"/api.php/v2.3/"):"/apirest.php/")+endpoint;
        string url=GlpiSettings.Normalize(cfg.Url)+path;
        string method=payload==null?"GET":"POST";
        var headers=new Dictionary<string,string>();
        headers["Accept"]="application/json";
        headers["Content-Type"]=V2&&endpoint=="token"?"application/x-www-form-urlencoded":"application/json";
        if(V2){
            if(endpoint!="token")headers["Authorization"]="Bearer "+cfg.User;
        }else{
            if(!String.IsNullOrEmpty(cfg.App))headers["App-Token"]=cfg.App;
            if(endpoint=="initSession")headers["Authorization"]="user_token "+cfg.User;
            else headers["Session-Token"]=session;
        }
        string prefix=stage+" · "+(cfg.WinHttp?"WinHTTP Direct":".NET")+" · "+method+" "+path.Split(new char[]{'?'})[0]+"\r\n";
        try{
            if(cfg.WinHttp)return WindowsSend(url,method,headers,payload,endpoint=="token",out range);
            return ManagedSend(url,method,headers,payload,endpoint=="token",out range);
        }catch(WebException e){
            using(var res=e.Response as HttpWebResponse){
                throw new Exception(prefix+(res==null?TransportError(e):HttpError((int)res.StatusCode,endpoint=="token")));
            }
        }catch(ProtocolFailure e){throw new Exception(prefix+e.Message);}
        catch(Exception e){throw new Exception(prefix+TransportError(e));}
    }
    sealed class ProtocolFailure:Exception {public ProtocolFailure(string text):base(text){}}
    internal static HttpWebRequest BuildRequest(string url,string method,Dictionary<string,string> headers){
        var req=(HttpWebRequest)WebRequest.Create(url);
        req.Method=method;
        req.AllowAutoRedirect=false;
        req.Timeout=req.ReadWriteTimeout=30000;
        req.KeepAlive=false;
        req.Pipelined=false;
        req.ServicePoint.Expect100Continue=false;
        req.UserAgent="ShadowDesk/2.2.2";
        req.Accept=headers["Accept"];req.ContentType=headers["Content-Type"];
        foreach(var h in headers)if(h.Key!="Accept"&&h.Key!="Content-Type")req.Headers[h.Key]=h.Value;
        return req;
    }
    static string ManagedSend(string url,string method,Dictionary<string,string> headers,string payload,bool token,out string range){
        var req=BuildRequest(url,method,headers);
        if(payload!=null){
            byte[] buf=Encoding.UTF8.GetBytes(payload);
            try{
                req.ContentLength=buf.Length;
                using(var stream=req.GetRequestStream())stream.Write(buf,0,buf.Length);
            }finally{Array.Clear(buf,0,buf.Length);}
        }
        using(var response=(HttpWebResponse)req.GetResponse()){
            if((int)response.StatusCode>=300)throw new ProtocolFailure(HttpError((int)response.StatusCode,token));
            range=response.Headers["Content-Range"]??"";
            using(var reader=new StreamReader(response.GetResponseStream(),Encoding.UTF8))return reader.ReadToEnd();
        }
    }
    const string WinLib="winhttp.dll";
    [DllImport(WinLib,CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
    static extern IntPtr WinHttpOpen(string agent,uint access,string proxy,string bypass,uint flags);
    [DllImport(WinLib,ExactSpelling=true,SetLastError=true)]
    static extern bool WinHttpSetTimeouts(IntPtr handle,int resolve,int connect,int send,int receive);
    [DllImport(WinLib,CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
    static extern IntPtr WinHttpConnect(IntPtr session,string server,ushort port,uint reserved);
    [DllImport(WinLib,CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
    static extern IntPtr WinHttpOpenRequest(IntPtr connection,string verb,string path,string version,string referer,IntPtr accepts,uint flags);
    [DllImport(WinLib,ExactSpelling=true,SetLastError=true)]
    static extern bool WinHttpSetOption(IntPtr req,uint option,ref uint value,uint length);
    [DllImport(WinLib,CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
    static extern bool WinHttpSendRequest(IntPtr req,string headers,uint length,IntPtr data,uint size,uint total,IntPtr context);
    [DllImport(WinLib,ExactSpelling=true,SetLastError=true)]
    static extern bool WinHttpReceiveResponse(IntPtr req,IntPtr reserved);
    [DllImport(WinLib,ExactSpelling=true,SetLastError=true)]
    static extern bool WinHttpQueryHeaders(IntPtr req,uint level,IntPtr name,[Out] byte[] bytes,ref uint length,IntPtr index);
    [DllImport(WinLib,ExactSpelling=true,SetLastError=true)]
    static extern bool WinHttpReadData(IntPtr req,[Out] byte[] bytes,uint size,out uint read);
    [DllImport(WinLib,ExactSpelling=true)]
    static extern bool WinHttpCloseHandle(IntPtr handle);

    static void CheckNative(bool ok,string step){
        if(ok)return;
        int code=Marshal.GetLastWin32Error();
        string hint=code==12002?"Тайм-аут.":code==12007?"Имя сервера не разрешено.":
            code==12029?"Не удалось установить соединение.":code==12030?"Соединение прервано.":
            code==12175?"Ошибка TLS или проверки сертификата.":code==12152?"Некорректный ответ HTTP.":"";
        throw new ProtocolFailure(step+" · Win32 "+code+" · "+hint);
    }
    static string WindowsSend(string url,string method,Dictionary<string,string> headers,string payload,bool token,out string range){
        Uri uri=new Uri(url);
        if(uri.Scheme!=Uri.UriSchemeHttps)throw new ProtocolFailure("Требуется HTTPS.");
        var lines=new StringBuilder();
        foreach(var h in headers){
            if(Regex.IsMatch(h.Value,@"[\x00-\x1f\x7f]"))throw new ProtocolFailure("Недопустимый символ в заголовке.");
            lines.Append(h.Key).Append(": ").Append(h.Value).Append("\r\n");
        }
        var zero=IntPtr.Zero;
        IntPtr client=zero,connection=zero,req=zero;
        byte[] body=payload==null?new byte[0]:Encoding.UTF8.GetBytes(payload);
        GCHandle pin=new GCHandle();
        string step="WinHttpOpen";
        try{
            client=WinHttpOpen("ShadowDesk/2.2.2",4,null,null,0);
            CheckNative(client!=zero,step);
            step="WinHttpSetTimeouts";
            CheckNative(WinHttpSetTimeouts(client,15000,20000,30000,30000),step);
            step="WinHttpConnect";
            connection=WinHttpConnect(client,uri.IdnHost,(ushort)uri.Port,0);
            CheckNative(connection!=zero,step);
            step="WinHttpOpenRequest";
            req=WinHttpOpenRequest(connection,method,uri.PathAndQuery,null,null,zero,0x00800000);
            CheckNative(req!=zero,step);
            step="WinHttpSetOption";
            uint disabled=1|2|4; // Cookies, redirects and automatic authentication
            CheckNative(WinHttpSetOption(req,63,ref disabled,4),step);
            step="WinHttpSendRequest";
            IntPtr data=zero;
            if(body.Length>0){pin=GCHandle.Alloc(body,GCHandleType.Pinned);data=pin.AddrOfPinnedObject();}
            CheckNative(WinHttpSendRequest(req,lines.ToString(),(uint)lines.Length,data,(uint)body.Length,(uint)body.Length,zero),step);
            step="WinHttpReceiveResponse";
            CheckNative(WinHttpReceiveResponse(req,zero),step);
            step="WinHttpQueryHeaders";
            byte[] buf=new byte[16384];
            uint length=4;
            CheckNative(WinHttpQueryHeaders(req,19|0x20000000,zero,buf,ref length,zero),step);
            int code=BitConverter.ToInt32(buf,0);
            if(code<200||code>=300)throw new ProtocolFailure(HttpError(code,token));
            length=(uint)buf.Length;
            range=WinHttpQueryHeaders(req,53,zero,buf,ref length,zero)?
                Encoding.Unicode.GetString(buf,0,(int)length).TrimEnd('\0'):"";
            step="WinHttpReadData";
            using(var output=new MemoryStream()){
                while(true){
                    uint read;
                    CheckNative(WinHttpReadData(req,buf,(uint)buf.Length,out read),step);
                    if(read==0)break;
                    if(output.Length+read>16777216)throw new ProtocolFailure("Ответ GLPI больше 16 МБ.");
                    output.Write(buf,0,(int)read);
                }
                return Encoding.UTF8.GetString(output.GetBuffer(),0,(int)output.Length).TrimStart('\uFEFF');
            }
        }catch(ProtocolFailure){throw;}
        catch(Exception e){throw new ProtocolFailure(step+" · "+TransportError(e));}
        finally{
            if(req!=zero)WinHttpCloseHandle(req);
            if(pin.IsAllocated)pin.Free();
            Array.Clear(body,0,body.Length);
            if(connection!=zero)WinHttpCloseHandle(connection);
            if(client!=zero)WinHttpCloseHandle(client);
        }
    }
    object Call(string path,object input,out string range){
        string text=Send(path,input==null?null:json.Serialize(V2?input:(object)new {input=input}),out range);
        if(String.IsNullOrWhiteSpace(text))throw new Exception("GLPI вернул пустой ответ.");
        try{return json.DeserializeObject(text);}
        catch{throw new Exception("Ожидался JSON. Проверьте адрес API и настройки единого входа.");}
    }
    public T Run<T>(Func<GlpiApi,T> work){
        string range;
        if(V2)return work(this);
        session=Field(Call("initSession",null,out range) as Row,"session_token");
        if(String.IsNullOrWhiteSpace(session))throw new Exception("GLPI не выдал токен сеанса.");
        try{return work(this);}
        finally{try{Send("killSession",null,out range);}catch{}session=null;}
    }
    public List<Row> List(string type,int limit,out int total){
        List<Row> rows=new List<Row>();
        var ids=new HashSet<int>();
        total=-1;
        while(rows.Count<limit){
            int start=rows.Count;
            string range;
            string path=V2?Route(type)+"?sort=id:desc&start="+start+"&limit="+Math.Min(50,limit-start):
                type+"/?get_hateoas=false&sort=id&order=DESC&range="+start+"-"+Math.Min(start+49,limit-1);
            object response=Call(path,null,out range);
            var page=response as object[];
            if(page==null&&response is Row)page=((Row)response).Values.ToArray();
            if(page==null)throw new Exception("GLPI не вернул список. Проверьте права профиля.");
            int n;
            if(range.Contains("/")&&Int32.TryParse(range.Split(new char[]{'/'}).Last(),out n))total=n;
            if(page.Length==0)break;
            foreach(object item in page){
                Row row=item as Row;
                int id=Number(row,"id");
                if(id<=0||!ids.Add(id))throw new Exception("Список изменился или сервер повторил страницу. Обновите данные.");
                if(V2){
                    if(type=="User")row["name"]=Field(row,"username");
                    object status;
                    if(row.TryGetValue("status",out status)&&status is Row)row["status"]=Number((Row)status,"id");
                }
                rows.Add(row);
            }
            if(total>=0?rows.Count>=total:page.Length<50)break;
        }
        return rows;
    }
    public int Add(string type,object input){
        string range;
        int id=Number(Call(V2?Route(type):type+"/",input,out range) as Row,"id");
        if(id<=0)throw new Exception("Сервер не подтвердил создание записи.");
        return id;
    }
    public int Create(string title,string body,int type){
        return Add("Ticket",new {name=title,content=WebUtility.HtmlEncode(body).Replace("\r","").Replace("\n","<br>"),type=type});
    }
    public int Reply(int id,string body,bool hidden){
        if(V2)return Add("Assistance/Ticket/"+id+"/Timeline/Followup",new {content=WebUtility.HtmlEncode(body).Replace("\r","").Replace("\n","<br>"),is_private=hidden});
        return Add("ITILFollowup",new {itemtype="Ticket",items_id=id,content=WebUtility.HtmlEncode(body).Replace("\r","").Replace("\n","<br>"),is_private=hidden?1:0});
    }
}

internal static class DeskData {
    internal static readonly string[] States={"Все статусы","Новая","Назначена","Запланирована","Ожидает","Решена","Закрыта"};
    internal static readonly string[] Priority={"—","Очень низкий","Низкий","Средний","Высокий","Очень высокий","Критический"};
    internal static string Label(string[] labels,int n){return n>0&&n<labels.Length?labels[n]:"Прочее";}
    internal static bool Match(Row row,string query,int state,int days,DateTime today){
        if(state>0&&GlpiApi.Number(row,"status")!=state)return false;
        DateTime date;
        if(days>0&&(!DateTime.TryParse(GlpiApi.Field(row,"date"),CultureInfo.InvariantCulture,DateTimeStyles.None,out date)||
            date.Date<today.Date.AddDays(1-days)||date.Date>today.Date))return false;
        return query.Length==0||new[]{"id","name","content","firstname","realname","serial","comment"}.Any(k=>
            GlpiApi.Field(row,k).IndexOf(query,StringComparison.OrdinalIgnoreCase)>=0);
    }
    internal static IEnumerable<string[]> Report(List<Row> rows){
        foreach(var key in new[]{"status","priority","type"}){
            string heading=key=="status"?"Статус":key=="priority"?"Приоритет":"Тип";
            string[] labels=key=="status"?States:key=="priority"?Priority:new[]{"","Инцидент","Запрос"};
            foreach(var group in rows.GroupBy(r=>GlpiApi.Number(r,key)).OrderBy(g=>g.Key))
                yield return new[]{heading,Label(labels,group.Key),group.Count().ToString(),((double)group.Count()/rows.Count).ToString("P1")};
        }
    }
}

internal sealed class GlpiWindow:Form {
    readonly string[] pages={"Заявки","Отчёты","Пользователи","Группы","Оборудование"};
    readonly string[] types={"Ticket","Ticket","User","Group","Computer"};
    readonly int[] days={0,7,30,90};
    readonly ComboBox page=new ComboBox(),state=new ComboBox(),period=new ComboBox();
    readonly TextBox search=new TextBox(),details=new TextBox();
    readonly Label summary=new Label();
    readonly DataGridView grid=new DataGridView();
    readonly Button create,reply,web,export,load,config;
    readonly FlowLayoutPanel controls=new FlowLayoutPanel();
    GlpiSettings cfg;
    List<Row> data=new List<Row>();
    bool busy,changing;
    int total=-1;
    string loaded="",stamp="";
    const int Limit=1000;

    static ComboBox SelectBox(ComboBox b,string[] items,int width){
        b.DropDownStyle=ComboBoxStyle.DropDownList;b.Width=width;b.Items.AddRange(items);b.SelectedIndex=0;
        b.Margin=new Padding(4,8,4,0);return b;
    }
    static Button Btn(string name,int width,EventHandler click){
        Button b=Palette.Button(name,width,34);b.Click+=click;return b;
    }
    public GlpiWindow(){
        Text="ShadowDesk   /   GLPI";Font=Palette.FontOf(14,false);
        BackColor=Color.White;StartPosition=FormStartPosition.CenterParent;
        Size=new Size(1100,720);MinimumSize=new Size(940,565);
        controls.Dock=DockStyle.Top;controls.Height=104;controls.Padding=new Padding(9,8,0,0);
        search.Width=213;search.Margin=new Padding(5,8,5,0);
        NativeUi.SetCueText(search,"Поиск по ID или тексту");
        load=Btn("Обновить",105,async delegate {await Reload();});
        config=Btn("Настройки",108,async delegate{if(Configure())await Reload();});
        create=Btn("+ Заявка",103,delegate{Compose(null,null);});
        reply=Btn("Ответить",100,delegate{if(Current!=null)Compose(Current,null);});
        web=Btn("В GLPI",83,delegate{OpenWeb();});
        export=Btn("CSV",67,delegate{Export();});
        controls.Controls.AddRange(new Control[]{SelectBox(page,pages,160),search,SelectBox(state,DeskData.States,150),
            SelectBox(period,new[]{"Все даты","За 7 дней","За 30 дней","За 90 дней"},132),load,config});
        controls.SetFlowBreak(config,true);
        controls.Controls.AddRange(new Control[]{create,reply,web,export});
        summary.Dock=DockStyle.Top;summary.Height=40;summary.Padding=new Padding(14,0,0,0);
        summary.ForeColor=Palette.Muted;summary.TextAlign=ContentAlignment.MiddleLeft;
        details.Dock=DockStyle.Bottom;details.Height=108;details.Multiline=true;details.ReadOnly=true;
        details.ScrollBars=ScrollBars.Vertical;details.BackColor=Palette.Side;
        grid.Dock=DockStyle.Fill;grid.BackgroundColor=Color.White;grid.BorderStyle=BorderStyle.None;
        grid.AllowUserToAddRows=grid.AllowUserToDeleteRows=grid.AllowUserToResizeRows=false;
        grid.RowHeadersVisible=false;grid.ReadOnly=true;grid.MultiSelect=false;grid.SelectionMode=DataGridViewSelectionMode.FullRowSelect;
        grid.AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill;grid.RowTemplate.Height=34;
        grid.ColumnHeadersHeight=37;grid.GridColor=Palette.Light;grid.CellBorderStyle=DataGridViewCellBorderStyle.SingleHorizontal;
        grid.DefaultCellStyle.SelectionBackColor=Palette.Blue;grid.DefaultCellStyle.SelectionForeColor=Color.White;
        grid.DefaultCellStyle.Padding=new Padding(5,0,0,0);
        Controls.Add(grid);Controls.Add(details);Controls.Add(summary);Controls.Add(controls);
        page.SelectedIndexChanged+=delegate{if(!changing)OpenPage(page.SelectedIndex,null);};
        search.TextChanged+=delegate{if(!changing)Render();};
        state.SelectedIndexChanged+=delegate{if(!changing)Render();};
        period.SelectedIndexChanged+=delegate{if(!changing)Render();};
        grid.SelectionChanged+=delegate{if(!changing)Describe();};
        grid.CellDoubleClick+=delegate(object s,DataGridViewCellEventArgs e){if(e.RowIndex>=0)OpenWeb();};
        try{cfg=GlpiSettings.Load();}catch{summary.Text="Не удалось прочитать профиль GLPI. Настройте его заново.";}
    }
    Row Current {get{return grid.SelectedRows.Count==0?null:grid.SelectedRows[0].Tag as Row;}}
    int Index {get{return page.SelectedIndex;}}
    public async void OpenPage(int index,string host){
        if(busy){MessageBox.Show(this,"Дождитесь окончания запроса GLPI.");return;}
        if(index==5){if(Configure())await Reload();else if(cfg==null)Render();return;}
        changing=true;page.SelectedIndex=index;search.Clear();state.SelectedIndex=period.SelectedIndex=0;changing=false;
        if(cfg==null&&!Configure()){Render();return;}
        if(host!=null){Render();Compose(null,host);return;}
        if(loaded==types[Index])Render();else await Reload();
    }
    void Lock(bool value){
        busy=value;controls.Enabled=!value;UseWaitCursor=value;
        if(value)summary.Text="Запрос к GLPI…";
    }
    async Task Reload(){
        if(busy)return;
        if(cfg==null&&!Configure())return;
        string t=types[Index];
        Lock(true);
        try{
            int count=-1;
            var list=await Task.Run(()=>new GlpiApi(cfg).Run(api=>api.List(t,Limit,out count)));
            if(IsDisposed)return;
            total=count;data=list;loaded=t;stamp=DateTime.Now.ToString("HH:mm");Render();
        }catch(Exception e){
            if(!IsDisposed){loaded="";data.Clear();Render();summary.Text=e.Message;}
        }finally{if(!IsDisposed)Lock(false);}
    }
    void Describe(){
        Row r=Current;
        web.Enabled=r!=null;reply.Enabled=r!=null&&Index==0;
        if(r==null){details.Clear();return;}
        details.Text=GlpiApi.Plain(GlpiApi.Field(r,Index==0?"content":"comment")).Replace("\0","");
    }
    void Render(){
        changing=true;grid.SuspendLayout();
        try{
            bool tickets=Index<2;
            create.Visible=reply.Visible=Index==0;
            web.Visible=details.Visible=Index!=1;
            state.Enabled=period.Enabled=tickets;
            grid.Rows.Clear();grid.Columns.Clear();
            string[] names=Index==0?new[]{"ID","Тема","Статус","Приоритет","Открыта"}:
                Index==1?new[]{"Показатель","Значение","Количество","Доля"}:
                Index==2?new[]{"ID","Логин","Имя","Фамилия"}:
                Index==3?new[]{"ID","Группа","Комментарий"}:new[]{"ID","Компьютер","Серийный номер","Инвентарный номер"};
            foreach(string name in names)grid.Columns.Add(name,name);
            if(Index!=1){grid.Columns[0].FillWeight=45;grid.Columns[1].FillWeight=205;}
            if(Index==0)grid.Columns[4].FillWeight=125;
            var rows=loaded!=types[Index]?new List<Row>():data.Where(r=>DeskData.Match(r,search.Text.Trim(),
                tickets?state.SelectedIndex:0,tickets?days[period.SelectedIndex]:0,DateTime.Today)).ToList();
            if(Index==1){foreach(var cells in DeskData.Report(rows))grid.Rows.Add(cells);}
            else foreach(Row r in rows){
                string id=GlpiApi.Field(r,"id"),name=GlpiApi.Plain(GlpiApi.Field(r,"name"));
                string[] cells=Index==0?new[]{id,name,DeskData.Label(DeskData.States,GlpiApi.Number(r,"status")),
                    DeskData.Label(DeskData.Priority,GlpiApi.Number(r,"priority")),GlpiApi.Field(r,"date")}:
                    Index==2?new[]{id,name,GlpiApi.Field(r,"firstname"),GlpiApi.Field(r,"realname")}:
                    Index==3?new[]{id,name,GlpiApi.Plain(GlpiApi.Field(r,"comment"))}:
                    new[]{id,name,GlpiApi.Field(r,"serial"),GlpiApi.Field(r,"otherserial")};
                grid.Rows[grid.Rows.Add(cells)].Tag=r;
            }
            export.Enabled=rows.Count>0;
            summary.Text=loaded!=types[Index]?"Нажмите «Обновить» для загрузки.":
                "В выборке "+rows.Count+"   ·   Загружено "+data.Count+" из "+(total<0?"?":total.ToString())+
                (total>data.Count||total<0?"   ·   Возможна неполная выборка":"")+"   ·   "+stamp+(tickets?"   ·   Период по дате открытия":"");
        }finally{grid.ResumeLayout();changing=false;Describe();}
    }
    void OpenWeb(){
        if(busy||Current==null||cfg==null)return;
        try{System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
            GlpiSettings.Normalize(cfg.Url)+"/front/"+types[Index].ToLowerInvariant()+".form.php?id="+GlpiApi.Number(Current,"id")){UseShellExecute=true});}
        catch(Exception ex){MessageBox.Show(this,ex.Message);}
    }
    void Export(){
        using(var file=new SaveFileDialog {Filter="CSV UTF-8|*.csv",FileName="GLPI_"+pages[Index]+"_"+DateTime.Today.ToString("yyyyMMdd")+".csv"}){
            if(file.ShowDialog(this)!=DialogResult.OK)return;
            try{using(var writer=new StreamWriter(file.FileName,false,new UTF8Encoding(true))){
                writer.WriteLine(String.Join(";",grid.Columns.Cast<DataGridViewColumn>().Select(c=>GlpiApi.Csv(c.HeaderText))));
                foreach(DataGridViewRow row in grid.Rows)writer.WriteLine(String.Join(";",row.Cells.Cast<DataGridViewCell>().Select(c=>GlpiApi.Csv(Convert.ToString(c.Value)))));
            }}catch(Exception ex){MessageBox.Show(this,ex.Message);}
        }
    }
    static Form Dialog(string title,int height){
        return new Form {Text=title,ClientSize=new Size(570,height),StartPosition=FormStartPosition.CenterParent,
            Font=Palette.FontOf(14,false),FormBorderStyle=FormBorderStyle.FixedDialog,MaximizeBox=false,MinimizeBox=false,
            ShowInTaskbar=false,BackColor=Color.White};
    }
    static TextBox FieldBox(Form f,string label,int y,bool secret=false){
        f.Controls.Add(new Label {Text=label,Location=new Point(20,y),AutoSize=true});
        TextBox box=new TextBox {Location=new Point(22,y+25),Width=525,UseSystemPasswordChar=secret};
        f.Controls.Add(box);return box;
    }
    bool Configure(){
        using(Form f=Dialog("GLPI   /   Подключение",577)){
            var url=FieldBox(f,"Адрес GLPI",14);
            url.Text=cfg==null?"":cfg.Url+(cfg.Modern?"/api.php/v2.3":"/apirest.php");
            var mode=SelectBox(new ComboBox(),new[]{"V2.3   ·   OAuth 2.0   /   Access Token","V2.3   ·   OAuth 2.0   /   Password Grant","V1   ·   User Token и App Token"},524);
            mode.Location=new Point(22,81);f.Controls.Add(mode);
            var user=FieldBox(f,"",122,true);
            var app=FieldBox(f,"",189,true);
            var login=FieldBox(f,"Логин GLPI",256);
            var password=FieldBox(f,"Пароль GLPI",323,true);
            var native=new CheckBox {Location=new Point(22,386),AutoSize=true,Text="Использовать WinHTTP вместо .NET",Checked=cfg==null||cfg.WinHttp};
            f.Controls.Add(native);
            TextBox message=new TextBox {Location=new Point(22,418),Size=new Size(525,82),Multiline=true,ReadOnly=true,
                ScrollBars=ScrollBars.Vertical,BackColor=Palette.Side,BorderStyle=BorderStyle.None};
            f.Controls.Add(message);
            Action update=delegate {
                int m=mode.SelectedIndex;
                user.Clear();app.Clear();login.Clear();password.Clear();
                user.UseSystemPasswordChar=m!=1;
                foreach(Label l in f.Controls.OfType<Label>()){
                    if(l.Top==122)l.Text=m==0?"Access Token без префикса Bearer":m==1?"Client ID":"User Token";
                    if(l.Top==189){l.Text=m==1?"Client Secret":"App Token, если требуется";l.Visible=m!=0;}
                    if(l.Top==256||l.Top==323)l.Visible=m==1;
                }
                app.Visible=m!=0;login.Visible=password.Visible=m==1;
                message.Text=m==1?"Нужен клиент GLPI с Password Grant и областью api. Сохраняется только полученный токен. Пароль и Client Secret на диск не записываются.":
                    "Для проверки сохранённого профиля оставьте поля токенов пустыми. При смене адреса заполните их заново.";
            };
            mode.SelectedIndex=cfg!=null&&!cfg.Modern?2:0;
            update();mode.SelectedIndexChanged+=delegate{update();};
            Button forget=Btn("Забыть профиль",150,delegate{
                if(MessageBox.Show(f,"Удалить профиль GLPI с этого компьютера?","GLPI",MessageBoxButtons.YesNo)!=DialogResult.Yes)return;
                try{GlpiSettings.Forget();cfg=null;data.Clear();loaded="";Render();f.DialogResult=DialogResult.Cancel;}
                catch(Exception e){message.Text=e.Message;}
            });
            forget.Location=new Point(20,516);
            Button save=Btn("Проверить и сохранить",224,async delegate {
                try{
                    string root=GlpiSettings.Normalize(url.Text);
                    bool modern=mode.SelectedIndex!=2;
                    var next=new GlpiSettings {WinHttp=native.Checked,Url=root,Modern=modern,User=user.Text.Trim(),App=app.Text.Trim()};
                    if(mode.SelectedIndex==1){
                        string client=next.User,secret=next.App,loginName=login.Text.Trim(),pwd=password.Text;
                        if(client==""||secret==""||loginName==""||pwd=="")throw new Exception("Заполните все четыре поля OAuth.");
                        next.App="";f.Enabled=false;message.Text="Вход в GLPI…";
                        next.User=await Task.Run(()=>new GlpiApi(next).Login(client,secret,loginName,pwd));
                        if(f.IsDisposed)return;

                    }
                    if(next.User==""&&next.App==""&&cfg!=null&&modern==cfg.Modern&&root==cfg.Url){next.User=cfg.User;next.App=cfg.App;}
                    if(next.User==""||Regex.IsMatch(next.User+next.App,@"[\s\p{C}]"))throw new Exception("Введите действующий токен выбранной версии API.");
                    f.Enabled=false;message.Text="Проверяю доступ к заявкам…";
                    await Task.Run(()=>new GlpiApi(next).Run(api=>{int totalRows;return api.List("Ticket",1,out totalRows);}));
                    if(f.IsDisposed)return;
                    password.Clear();app.Clear();next.Save();cfg=next;data.Clear();loaded="";Render();
                    f.DialogResult=DialogResult.OK;
                }catch(Exception e){if(!f.IsDisposed)message.Text=e.Message;}
                finally{if(!f.IsDisposed)f.Enabled=true;}
            });
            save.Location=new Point(322,516);
            f.Controls.AddRange(new Control[]{forget,save});
            f.AcceptButton=save;
            return f.ShowDialog(this)==DialogResult.OK;
        }
    }
    async void Compose(Row ticket,string host){
        if(busy)return;
        if(cfg==null&&!Configure())return;
        int id=GlpiApi.Number(ticket,"id");
        bool isReply=ticket!=null;
        using(Form f=Dialog(isReply?"Комментарий к заявке № "+id:"Новая заявка GLPI",470)){
            var title=FieldBox(f,"Тема",18);
            title.Text=isReply?GlpiApi.Plain(GlpiApi.Field(ticket,"name")):host==null?"":"["+host+"] ";
            title.ReadOnly=isReply;title.MaxLength=255;
            var body=FieldBox(f,isReply?"Комментарий":"Описание",88);
            body.Multiline=true;body.ScrollBars=ScrollBars.Vertical;body.Height=197;
            if(host!=null)body.Text="Компьютер: "+host+"\r\n";
            var mode=SelectBox(new ComboBox(),isReply?new[]{"Приватный комментарий","Публичный комментарий"}:new[]{"Инцидент","Запрос"},250);
            mode.Location=new Point(22,328);
            f.Controls.Add(mode);
            f.Controls.Add(new Label {Location=new Point(22,369),Size=new Size(520,33),Text=cfg.Url,AutoEllipsis=true});
            var ok=Btn(isReply?"Отправить":"Создать",140,delegate{
                if(title.Text.Trim()==""||body.Text.Trim()==""){MessageBox.Show(f,"Заполните тему и текст.");return;}
                if(isReply&&mode.SelectedIndex==1&&MessageBox.Show(f,"Опубликовать комментарий в заявке № "+id+"?","GLPI",
                    MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
                f.DialogResult=DialogResult.OK;
            });
            ok.Location=new Point(405,412);f.Controls.Add(ok);
            while(f.ShowDialog(this)==DialogResult.OK){
                string subject=title.Text.Trim(),text=body.Text.Trim();int option=mode.SelectedIndex;
                Lock(true);int result;
                try{
                    result=await Task.Run(()=>new GlpiApi(cfg).Run(api=>isReply?api.Reply(id,text,option==0):api.Create(subject,text,option+1)));
                }catch(Exception e){
                    if(IsDisposed)return;
                    MessageBox.Show(this,e.Message+"\r\nСначала проверьте GLPI. Повторная отправка может создать дубликат.","GLPI");
                    continue;
                }finally{if(!IsDisposed)Lock(false);}
                if(IsDisposed)return;
                MessageBox.Show(this,isReply?"Комментарий добавлен к заявке № "+id:"Создана заявка № "+result,"GLPI");
                await Reload();return;
            }
        }
    }
}
}
