using System;using System.Reflection;using System.IO;using System.Globalization;using UnityEditor;using UnityEngine;
public static class UnityT200 {
 public static void Run(){
 try{
 string dir=Environment.GetEnvironmentVariable("T200_OUTPUT");int n=int.Parse(Environment.GetEnvironmentVariable("T200_N"));int seed=int.Parse(Environment.GetEnvironmentVariable("T200_SEED"));string arm=Environment.GetEnvironmentVariable("T200_ARM");string stem=Environment.GetEnvironmentVariable("T200_STEM");string dst=Path.Combine(dir,stem+".csv");
 Directory.CreateDirectory(dir);if(File.Exists(dst))throw new Exception("refuse overwrite");
 var asm=typeof(UnityT200).Assembly;
 File.WriteAllText(Path.Combine(dir,stem+".info"),"Unity="+Application.unityVersion+"\nplatform="+Application.platform+"\nbounds="+typeof(Bounds).Assembly.FullName+"\nbackend="+Type.GetType("Mono.Runtime")+"\nCPU="+SystemInfo.processorType+"\nN="+n+"\nseed="+seed+"\narm="+arm+"\n");
 if(stem=="smoke-O"||stem=="smoke-N"){var m=asm.GetType("IndependentTrace").GetMethod("Main",BindingFlags.Static|BindingFlags.NonPublic);int f;var saveOut=Console.Out;using(var tw=new StreamWriter(Path.Combine(dir,stem+".functional.log"))){try{Console.SetOut(tw);f=(int)m.Invoke(null,new object[]{arm=="N"?new[]{"N"}:new[]{"O","handoff"}});}finally{Console.SetOut(saveOut);}}if(f!=0)throw new Exception("targeted real-Unity trace failed: "+f);}
 var t=asm.GetType("KnownPlanPerf").GetMethod("Main",BindingFlags.Static|BindingFlags.NonPublic);int r=(int)t.Invoke(null,new object[]{new[]{dst,arm,n.ToString(),seed.ToString(),"60","240"}});if(r!=0)throw new Exception("bench result="+r);File.WriteAllText(Path.Combine(dir,stem+".ok"),DateTime.UtcNow.ToString("O"));Debug.Log("T200_DONE "+stem);
 }catch(Exception e){Debug.LogError("T200_FAILED "+e); EditorApplication.Exit(3);return;} EditorApplication.Exit(0);
 }
}
