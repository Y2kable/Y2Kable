using System;
using System.IO;
using System.IO.Pipes;
using System.Threading;
using System.Threading.Tasks;
internal static class ClientRecoveryTests
{
    internal static async Task Run()
    {
        Directory.CreateDirectory(AppPaths.Root);
        try{
            var host=Path.Combine(AppPaths.Root,"Y2Kable.exe");File.WriteAllText(host,"fixture");
            bool blocked=false;try{await ClientRecovery.ResetAsync(host);}catch(InvalidOperationException){blocked=true;}
            if(!blocked)throw new Exception("Host reset was not blocked.");
            foreach(bool accept in new[]{true,false}){
                string name="Y2Kable.RecoveryTest."+Guid.NewGuid().ToString("N");
                using var timeout=new CancellationTokenSource(10000);
                using var pipe=new NamedPipeServerStream(name,PipeDirection.InOut,1,PipeTransmissionMode.Byte,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
                var server=Task.Run(async()=>{
                    await pipe.WaitForConnectionAsync(timeout.Token);
                    using var reader=new StreamReader(pipe,leaveOpen:true);
                    using var writer=new StreamWriter(pipe,leaveOpen:true){AutoFlush=true};
                    if(await reader.ReadLineAsync(timeout.Token)!="{\"command\":\"reset\"}")throw new Exception("Wrong recovery command.");
                    await writer.WriteLineAsync(accept?"{\"ok\":true}":"{\"ok\":false,\"error\":\"Fixture refused\"}");
                });
                bool rejected=false;try{await ClientRecovery.SendResetAsync(name);}catch(IOException ex)when(ex.Message=="Fixture refused"){rejected=true;}
                await server;if(rejected==accept)throw new Exception("Recovery acknowledgment incorrectly handled.");
            }
            File.WriteAllText(Path.Combine(AppPaths.Root,"recovery-results.txt"),"PASS: host reset blocked; reset request delivered; acknowledgment accepted; client error preserved.");
        }catch(Exception ex){File.WriteAllText(Path.Combine(AppPaths.Root,"recovery-results.txt"),ex.ToString());Environment.ExitCode=1;}
    }
}
