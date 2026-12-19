using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;
namespace Overwatch.Game
{
    [HarmonyPatch(typeof(ObjectiveMarkerManager),"Initialize")]
    internal static class ObjectiveMarkerTemplatePatch
    {
        internal static ObjectiveMarker Template;
        private static void Postfix(ObjectiveMarker ___markerPrefab){Template=___markerPrefab;}
        /// <summary>Hot reload / mid-mission start: Initialize already ran, so read the prefab from the live manager.</summary>
        internal static void AttachLive()
        {
            if(Template!=null)return;
            var manager=Object.FindFirstObjectByType<ObjectiveMarkerManager>();
            if(manager!=null)Template=AccessTools.Field(typeof(ObjectiveMarkerManager),"markerPrefab")?.GetValue(manager) as ObjectiveMarker;
        }
    }
    internal sealed class NativeFormationMarker
    {
        internal GameObject Root;
        private Text _text;
        private FormationSymbolGraphic _symbol;
        internal static NativeFormationMarker Create(Transform parent)
        {
            var template=ObjectiveMarkerTemplatePatch.Template;if(template==null)return null;
            var marker=UnityEngine.Object.Instantiate(template,parent,false);
            marker.enabled=false;marker.gameObject.name="Overwatch formation marker";
            var result=new NativeFormationMarker{Root=marker.gameObject};
            result._text=marker.GetComponentInChildren<Text>(true);
            foreach(var graphic in marker.GetComponentsInChildren<Graphic>(true))graphic.raycastTarget=false;
            var icon=(Image)AccessTools.Field(typeof(MapMarker),"markerImg").GetValue(marker);
            if(icon!=null)
            {
                var go=new GameObject("Group role symbol",typeof(RectTransform),typeof(CanvasRenderer),typeof(FormationSymbolGraphic));
                go.layer=icon.gameObject.layer;go.transform.SetParent(icon.transform,false);
                var rect=(RectTransform)go.transform;rect.anchorMin=Vector2.zero;rect.anchorMax=Vector2.one;rect.offsetMin=rect.offsetMax=Vector2.zero;
                // The native sprite has large transparent margins; our vector frame does not.
                // Scale only the symbol, retaining the already-correct native text size.
                rect.localScale=Vector3.one*.189f;
                icon.gameObject.SetActive(true);
                if(result._text!=null)
                {
                    var center=marker.transform.InverseTransformPoint(icon.transform.position);
                    var caption=marker.transform.InverseTransformPoint(result._text.transform.position);
                    result._text.transform.position=marker.transform.TransformPoint(center+(caption-center)*.25f);
                }
                result._symbol=go.GetComponent<FormationSymbolGraphic>();result._symbol.raycastTarget=false;icon.enabled=false;
            }
            if(result._text!=null){result._text.supportRichText=false;result._text.raycastTarget=false;}
            return result;
        }
        internal void Update(DynamicMap map,GPos position,string name,FormationKind kind,bool visible)
        {Update(map,position,name,kind,visible,new Color(.25f,.72f,1,.95f));}
        internal void Update(DynamicMap map,GPos position,string name,FormationKind kind,bool visible,Color tint)
        {
            Root.SetActive(visible);if(!visible)return;
            Root.transform.localPosition=new Vector3(position.x*map.mapDisplayFactor,position.z*map.mapDisplayFactor,0);
            // Match ObjectiveMarker.UpdateMarker's orientation and zoom compensation exactly.
            Root.transform.eulerAngles=Vector3.zero;
            float zoom=map.mapImage.transform.localScale.x;
            Root.transform.localScale=Vector3.one/Mathf.Max(.000001f,Mathf.Abs(zoom));
            var blue=tint;
            if(_text!=null){_text.text=name??"";_text.color=blue;_text.enabled=true;_text.gameObject.SetActive(true);}
            if(_symbol!=null){_symbol.Kind=kind;_symbol.color=blue;_symbol.gameObject.SetActive(true);}
            Root.transform.SetAsLastSibling();
        }
        internal void Destroy(){if(Root!=null)UnityEngine.Object.Destroy(Root);}
    }
}
