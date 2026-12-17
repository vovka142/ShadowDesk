using System;
using System.Collections.Generic;
using System.Linq;
using System.Web.Script.Serialization;
using ShadowDesk;
using Row=System.Collections.Generic.Dictionary<string,object>;
class ApiTests:GlpiApi {
    public ApiTests():base(null){}
    int kills=0;
    internal override string Send(string endpoint,string payload,out string range){
        range="";
        if(endpoint=="initSession")return "{\"session_token\":\"fake\"}";
        if(endpoint=="killSession"){kills++;return "true";}
        if(endpoint.Contains("range=0-49")){range="0-0/2";return "[{\"id\":12,\"status\":1,\"name\":\"Тест\",\"date\":\"2026-10-10 14:31:00\",\"priority\":2,\"type\":1}]";}
        if(endpoint.Contains("range=1-50")){range="1-1/2";return "[{\"id\":11,\"status\":6,\"name\":\"Закрытая\"}]";}
        if(payload!=null){
            Row input=(Row)new JavaScriptSerializer().Deserialize<Row>(payload)["input"];
            if(endpoint=="Ticket/"&&Number(input,"type")==1&&Field(input,"name")=="Тест")return "{\"id\":53}";
            if(endpoint=="ITILFollowup/"&&Number(input,"items_id")==53&&Number(input,"is_private")==1)return "{\"id\":54}";
        }
        throw new InvalidOperationException(endpoint);
    }
    static void Check(bool test){if(!test)throw new Exception("Test failed");}
    static void Main(){
        ModernTests.Test();
        var err=new System.Net.WebException("private-test-value",new System.Net.Sockets.SocketException(10054),
            System.Net.WebExceptionStatus.ReceiveFailure,null);
        var text=GlpiApi.TransportError(err);
        Check(text.Contains("ReceiveFailure")&&!text.Contains("private-test-value"));
        Check(GlpiApi.HttpError(401,true)!=GlpiApi.HttpError(401,false));
        var request=GlpiApi.BuildRequest("https://127.0.0.1/api.php/token","POST",
            new Dictionary<string,string>{{"Accept","application/json"},{"Content-Type","application/x-www-form-urlencoded"}});
        Check(!request.AllowAutoRedirect&&!request.KeepAlive&&!request.Pipelined&&!request.ServicePoint.Expect100Continue);
        Console.WriteLine("Request settings and redaction OK");
        Check(GlpiSettings.Normalize("https://test.invalid/glpi/apirest.php/")=="https://test.invalid/glpi");
        foreach(string url in new[]{"http://test.invalid","https://u:p@test.invalid","https://test.invalid/?token=x"}){
            bool rejected=false;try{GlpiSettings.Normalize(url);}catch{rejected=true;}Check(rejected);
        }
        var api=new ApiTests();
        int total=0;
        var rows=api.Run(a=>a.List("Ticket",1000,out total));
        Check(total==2&&rows.Count==2);
        Check(DeskData.Match(rows[0],"тест",1,7,new DateTime(2026,10,16)));
        Check(!DeskData.Match(rows[0],"",0,7,new DateTime(2026,10,17)));
        Check(DeskData.Report(rows).Count()==6);
        Check(api.Run(a=>a.Create("Тест","Текст",1))==53);
        Check(api.Run(a=>a.Reply(53,"Ответ",true))==54);
        try{api.Run(a=>a.Add("Fail",null));}catch(InvalidOperationException){}
        Check(api.kills==4);
        Check(Csv(" =1").StartsWith("\"'"));
        var many=Enumerable.Range(1,150).Select(i=>new ActiveSessionInfo {SessionId=i,UserName="TestUser"+i}).ToList();
        Check(ComputerCard.FilterSessions(many,"").Count()==150);
        Check(ComputerCard.FilterSessions(many,"testUSER143").Single().SessionId==143);
        Check(ComputerCard.FilterSessions(many,"150").Single().SessionId==150);
        Check(new RowInfo{SessionCount=150,Users=new string('x',2000)}.Summary.Length<25);
        Console.WriteLine("GLPI fixtures, reports, session list OK");
    }
}
class ModernTests:GlpiApi {
    public ModernTests():base(new GlpiSettings {Modern=true,Url="https://test.invalid",User="fake"}){}
    internal override string Send(string endpoint,string payload,out string range){
        range="0-0/1";
        if(endpoint=="token"&&payload.Contains("scope=api")&&payload.Contains("password=x%26y"))return "{\"access_token\":\"sample\"}";
        if(endpoint=="Assistance/Ticket?sort=id:desc&start=0&limit=50")return "[{\"id\":50,\"status\":{\"id\":4}}]";
        if(endpoint=="Administration/User?sort=id:desc&start=0&limit=50")return "[{\"id\":7,\"username\":\"test\"}]";
        if(endpoint=="Assistance/Ticket"&&!payload.Contains("\"input\"")&&payload.Contains("\"type\":2"))return "{\"id\":99}";
        if(endpoint=="Assistance/Ticket/99/Timeline/Followup"&&payload.Contains("\"is_private\":true"))return "{\"id\":55}";
        throw new Exception(endpoint);
    }
    public static void Test(){
        var api=new ModernTests();
        int n;
        if(GlpiSettings.Normalize("https://test.invalid/api.php/v2.3")!="https://test.invalid"||
            api.Login("client","secret","login","x&y")!="sample"||
            Number(api.Run(a=>a.List("Ticket",1000,out n)).First(),"status")!=4||
            Field(api.List("User",1000,out n).First(),"name")!="test"||
            api.Create("Test","Example",2)!=99||api.Reply(99,"Reply",true)!=55)throw new Exception("V2");
        Console.WriteLine("V2.3 OK");
    }
}
