using System;
using System.Text;
using System.Runtime.InteropServices;

namespace Y2Kstation {
// Identify the USB adapter enclosing its logical controller ports. Never merge
// devices merely because their names, GUIDs or VID/PID values are the same.
public static class ControllerAdapter {
 [DllImport("cfgmgr32.dll",CharSet=CharSet.Unicode)]static extern uint CM_Locate_DevNodeW(out uint node,string id,uint flags);
 [DllImport("cfgmgr32.dll")]static extern uint CM_Get_Parent(out uint parent,uint node,uint flags);
 [DllImport("cfgmgr32.dll")]static extern uint CM_Get_Child(out uint child,uint node,uint flags);
 [DllImport("cfgmgr32.dll")]static extern uint CM_Get_Sibling(out uint sibling,uint node,uint flags);
 [DllImport("cfgmgr32.dll",CharSet=CharSet.Unicode)]static extern uint CM_Get_Device_IDW(uint node,StringBuilder id,uint length,uint flags);
 static string Id(uint node){var value=new StringBuilder(1024);return CM_Get_Device_IDW(node,value,1024,0)==0?value.ToString().ToUpperInvariant():"";}
 public static string Key(string path){int slot;return Describe(path,out slot);}
 public static int Slot(string path){int slot;Describe(path,out slot);return slot;}
 static string Describe(string path,out int slot){
  slot=0;
  if(String.IsNullOrEmpty(path))return "";
  try{
   if(!path.StartsWith(@"\\?\"))return "";string text=path.Substring(4);int end=text.LastIndexOf("#{",StringComparison.Ordinal);if(end>=0)text=text.Substring(0,end);text=text.Replace('#','\\');uint node;if(CM_Locate_DevNodeW(out node,text,0)!=0&&CM_Locate_DevNodeW(out node,text,1)!=0)return "";
   for(int depth=0;depth<8;depth++){string id=Id(node);uint parent;
    if(id.StartsWith(@"USB\VID_")&&!id.Contains("&MI_")){
     // Hyperkin's two-port N64 adapter exposes two USB children behind its
     // internal hub. Validate the hub and its two-port layout, not the name.
     if(id.StartsWith(@"USB\VID_2E24&PID_0BFF\")&&CM_Get_Parent(out parent,node,0)==0&&HyperkinHub(parent)){Int32.TryParse(id.Substring(id.LastIndexOf('&')+1),out slot);return "usb-adapter:"+Id(parent);}
     return "usb-adapter:"+id;
    }
    if(CM_Get_Parent(out parent,node,0)!=0)break;node=parent;
   }
  }catch{}return "";
 }
 static bool HyperkinHub(uint hub){
  if(!Id(hub).StartsWith(@"USB\VID_1A40&PID_0101\"))return false;uint child;if(CM_Get_Child(out child,hub,0)!=0)return false;int count=0;bool port3=false,port4=false;
  do{string id=Id(child);if(!id.StartsWith(@"USB\VID_2E24&PID_0BFF\"))return false;count++;port3|=id.EndsWith("&3");port4|=id.EndsWith("&4");uint next;if(CM_Get_Sibling(out next,child,0)!=0)break;child=next;}while(count<8);
  return count==2&&port3&&port4;
 }
}
}
