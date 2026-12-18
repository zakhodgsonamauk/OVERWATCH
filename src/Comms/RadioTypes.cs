namespace Overwatch.Comms
{
    // Kept separate from Events.cs so Unity-free policy code (and the logic tests)
    // can reference the radio enums without pulling in GPos/Snapshot.

    internal enum RadioRole
    {
        Tower,
        Awacs,
        Player,
        PlayerTower,
        PlayerFlight,
        PlayerAwacs,
        Game,
        System
    }

    internal enum RadioEventType
    {
        PlayerAircraftChanged,
        PlayerAircraftDestroyed,
        UnitDestroyed,
        PlayerKill,
        MissileThreat,
        SortieSuccessful,
        NewContact,
        TowerTakeoff,
        TowerAirborne,
        TowerApproach,
        TowerFinal,
        TowerLanded,
        RtbFuel,
        RtbVector,
        VectorToTarget,
        PictureUpdate,
        PlayerWeaponCall,
        PlayerDefensiveCall,
        PlayerEjectionCall,
        PlayerAcknowledgement,
        FriendlyWeaponCall,
        FriendlyDefensiveCall,
        BattlefieldChatter,
        GroundUnitUnderAttack,
        GroundSupportHail,
        GroundSupportAcknowledged,
        GroundSupportVector,
        GroundSupportDeclined,
        GroundSupportCompleted,
        GroundSupportCanceled,
        InGameComms,
        PlayerVoiceCommand,
        TowerReadbackRequired,
        VoiceCommandResponse,
        CriticalThreat,
        SupportHandoff,
        StrikeOpportunity,
        GroundSupportLead,
        RequestedPicture,
        PostEngagementRequest,
        PostEngagementReport,
        PostEngagementAck,
        LostContactCheck,
        SupportCoordination,
        CasBriefing,
        CasProgress,
        CasSupportComplete,
        FriendlyPilotEvent,
        CounterBatteryControl,
        CounterBatteryOffer,
        GroundRoutineChatter,
        FriendlyPilotRtb,
        NavalContact,NavalRequest,NavalReply,NavalWarning,NavalCoordination,NavalIntercom,NavalBrace,NavalDamage,NavalSinking,
        TowerGoAround,
        TowerThreatReport,TowerImpact,TowerLossCheck,TowerLossBroadcast,TowerCevRequest,
        BrokenArrowCall,BrokenArrowControl,
        NuclearMassLaunch,NuclearImpactLocations,
        CommandAuthorization,CommandMission,
        EasterEggChatter,EasterEggControl,EasterEggEvent,EasterEggEmergency,
        TowerNuclearPanic,
        NavalSupportAcknowledged,
        FriendlyFireEvidence,FriendlyFireGround,FriendlyFireAir,FriendlyFireNaval,FriendlyFireTower,FriendlyFireControl,FriendlyFireCommand,
        TowerSectorHandoff,
        EasterEggIntro,EasterEggLossBurst,EasterEggFinalCall,
        ExternalCommand,ExternalTactical,ExternalAir,ExternalTower,ExternalHq
    }

    internal static class RadioRoles
    {
        internal static bool AllowsPlayerSpeech(Config config, RadioRole role, RadioEventType type)
        {
            if (!IsPlayerRole(role)) return true;
            if (config == null) return false;
            switch (type) {
                case RadioEventType.PlayerWeaponCall: return config.PlayerWeaponCalls.Value;
                case RadioEventType.PlayerDefensiveCall: return config.PlayerDefensiveCalls.Value;
                case RadioEventType.PlayerEjectionCall: return config.PlayerEjectionCalls.Value;
                default: return config.PlayerAcknowledgements.Value;
            }
        }
        public static bool IsPlayerRole(RadioRole role)
        {
            return role == RadioRole.Player ||
                   role == RadioRole.PlayerTower ||
                   role == RadioRole.PlayerFlight ||
                   role == RadioRole.PlayerAwacs;
        }
    }
}
