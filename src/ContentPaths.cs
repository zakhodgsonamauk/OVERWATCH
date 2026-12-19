using System;
using System.IO;
namespace Overwatch {
 internal static class ContentPaths {
  /// <summary>Folder of this plug-in (services, Setup, pockettts, Overwatch.dll). A hot-loaded assembly has an empty Location
  /// (contract point 7), so look in BepInEx\hotplugins\OverwatchRadio first, then plugins\OverwatchRadio.</summary>
  internal static readonly string PluginRoot=FindRoot();
  static string FindRoot(){
   string location=typeof(Plugin).Assembly.Location;
   if(!string.IsNullOrEmpty(location))return Path.GetDirectoryName(location);
   string hot=Path.Combine(BepInEx.Paths.BepInExRootPath,"hotplugins","OverwatchRadio");
   if(Directory.Exists(hot))return hot;
   return Path.Combine(BepInEx.Paths.PluginPath,"OverwatchRadio");
  }
  internal static string Root=PluginRoot;
  internal static string At(string name)=>Path.Combine(Root,name);
 }
}
