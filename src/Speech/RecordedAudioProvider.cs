using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;

namespace Overwatch.Speech
{
    internal sealed class RecordedAudioProvider
    {
        internal const string OverlordVoiceId="__overlord_local__",PoolPrefix="__radio_pool__:";
        internal const string TaskingChoicesText = "Copy your tasking request. State your mission type: close air support, combat air patrol, suppression of enemy air defenses, strike, maritime strike, or search and destroy.";
        internal const string DepartureChoiceText = "Copy. Do you want a vertical or conventional departure?";
        const string DepartureChoiceResourcePrefix = "Overwatch.Audio.Cues.departure-choice-";
        static string DepartureChoiceResource(string actor) => DepartureChoiceResourcePrefix + actor + ".wav";
        internal static string DepartureChoiceVoiceFor(string actor)
        {
            if (string.IsNullOrEmpty(actor)) return null;
            return typeof(RecordedAudioProvider).Assembly.GetManifestResourceInfo(DepartureChoiceResource(actor)) == null ? null : PoolPrefix + actor;
        }
        const string TaskingChoicesResource = "Overwatch.Audio.Cues.overwatch-tasking-choices.wav";
        readonly Config settings;
        readonly object admission=new object();
        readonly HashSet<string> jobs=new HashSet<string>(StringComparer.Ordinal);
        readonly DecodedAudioCache cache=new DecodedAudioCache();
        public RecordedAudioProvider(Config config){settings=config;}
        internal static bool IsLocalVoice(string voice)=>voice==OverlordVoiceId||voice?.StartsWith(PoolPrefix,StringComparison.Ordinal)==true||Audio.TerminalRadioBurst.IsCameoVoice(voice)||Audio.EasterEggAudio.FinalForVoice(voice)!=null;
        string Identity(string voice,string text)=>(voice??"")+"\ncomponents="+CasComponentLibrary.Enabled+"\n"+(text??"");
        public bool TryGetCached(string voice,string text,out ClipData clip)
        {lock(admission)return cache.TryGet(Identity(voice,text),Math.Max(0,settings.CacheSize.Value),out clip);}
        static string Actor(string voice)
        {
            string actor=voice==OverlordVoiceId?"overlord":voice?.StartsWith(PoolPrefix,StringComparison.Ordinal)==true?voice.Substring(PoolPrefix.Length):null;
            return actor?.EndsWith("~hes",StringComparison.Ordinal)==true?actor.Substring(0,actor.Length-4):actor;
        }
        public bool IsPrepared(string voice,string text)
        {
            if(Audio.TerminalRadioBurst.IsCameoVoice(voice))return true;
            var cameo=Audio.EasterEggAudio.FinalForVoice(voice);
            if(cameo!=null)return cameo.Text==text;
            if (voice == OverlordVoiceId && text == TaskingChoicesText) return true;
            string actor=Actor(voice);
            if (text == DepartureChoiceText && voice != null && DepartureChoiceVoiceFor(actor) == voice) return true;
            return actor!=null&&(CasComponentLibrary.Current.IsPrepared(actor,text)||RecordedRadioLibrary.Current.IsPrepared(actor,text));
        }
        public bool Request(string voice,string text,Action<ClipData> onSuccess,Action<string> onFailure,bool allowHolding=true)
        {
            string key=Identity(voice,text);
            lock(admission){if(jobs.Count>=4||!jobs.Add(key))return false;}
            Task.Run(()=>{
                ClipData decoded=null;string problem=null;
                try
                {
                    decoded=Resolve(voice,text,allowHolding);
                    if(decoded?.Samples==null||decoded.Samples.Length==0)throw new InvalidDataException("The recording contains no samples.");
                    if(!decoded.HoldingResponse&&decoded.NativeRadioColor)
                        lock(admission)cache.Add(key,decoded,Math.Max(0,settings.CacheSize.Value));
                }
                catch(Exception failure){decoded=null;problem=failure.GetType().Name+": "+failure.Message;}
                finally{lock(admission)jobs.Remove(key);}
                if(decoded!=null)onSuccess?.Invoke(decoded);else onFailure?.Invoke(problem??"Recording unavailable.");
            });
            return true;
        }
        ClipData Resolve(string voice,string text,bool holdingAllowed)
        {
            if(Audio.SyntheticVoice.Is(voice))return Audio.SyntheticVoice.Render(voice,text);
            if(Audio.TerminalRadioBurst.IsCameoVoice(voice))return Audio.TerminalRadioBurst.CameoClip(voice==Audio.TerminalRadioBurst.PapiCameoVoice);
            var special=Audio.EasterEggAudio.FinalForVoice(voice);
            if(special!=null)
            {
                if(special.Text==text&&special.Audio.Value!=null)return special.Audio.Value;
                throw new InvalidDataException("The cameo recording does not match its caption.");
            }
            string actor=Actor(voice);
            bool departureChoice = text == DepartureChoiceText && voice != null && DepartureChoiceVoiceFor(actor) == voice;
            if (voice == OverlordVoiceId && text == TaskingChoicesText || departureChoice)
            {
                string resource = departureChoice ? DepartureChoiceResource(actor) : TaskingChoicesResource;
                using (var stream = typeof(RecordedAudioProvider).Assembly.GetManifestResourceStream(resource))
                using (var bytes = new MemoryStream())
                {
                    if (stream == null) throw new InvalidDataException("Recorded radio choice clip is missing.");
                    stream.CopyTo(bytes);
                    var clip = WavParser.Parse(bytes.ToArray());
                    clip.NativeRadioColor = true;
                    return clip;
                }
            }
            if(string.IsNullOrEmpty(actor))throw new InvalidDataException("No recorded actor was assigned.");
            Exception unavailable;
            try
            {
                if(CasComponentLibrary.Current.TryRead(actor,text,out var composed))return composed;
                if(RecordedRadioLibrary.Current.TryRead(actor,text,out var exact))return exact;
                int take=actor.IndexOf("~take-",StringComparison.Ordinal);
                if(take>=0)
                {
                    actor=actor.Substring(0,take);
                    if(RecordedRadioLibrary.Current.TryRead(actor,text,out var equivalent))return equivalent;
                }
                throw new InvalidDataException("No recording matches this transmission.");
            }
            catch(Exception failure){unavailable=failure;}
            var address=new Dictionary<string,string>{{"callsign",settings.EffectivePlayerCallsign},{"awacs",settings.AwacsCallsign.Value}};
            if(holdingAllowed&&RecordedRadioLibrary.Current.TryPick(actor,"recovery_hold",address,out var hold)&&RecordedRadioLibrary.Current.TryRead(actor,hold.Text,out var holding))
            {
                // Metadata belongs to this delivery. Never mutate a cached recording object.
                return new ClipData{Samples=holding.Samples,SampleRate=holding.SampleRate,NativeRadioColor=holding.NativeRadioColor,HoldingResponse=true,SpokenText=hold.Text,GroundCombatLevel=holding.GroundCombatLevel,EasterMusic=holding.EasterMusic,LawnmowerMusicOffsetMs=holding.LawnmowerMusicOffsetMs};
            }
            throw new InvalidDataException("Recording unavailable; use text fallback.",unavailable);
        }
    }
    internal sealed class ClipData
    {
        internal float GroundCombatLevel;
        internal bool EasterMusic;
        internal int LawnmowerMusicOffsetMs=-1;
        public bool HoldingResponse;
        public string SpokenText;
        public bool NativeRadioColor;
        public int SampleRate;
        public float[] Samples;
    }

    internal static class WavParser
    {
        public static ClipData Parse(byte[] wav) => WaveCodec.Decode(wav);
    }
}
