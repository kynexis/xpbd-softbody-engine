using Godot;

namespace SpaceSurvival.Creatures;

public static class EffectResolver
{
    private const float PLAYER_SELF_EFFECT_MOD = 0.1f;    // Minimal self-burn for player's own cells
    private const float ENEMY_SELF_EFFECT_MOD = 0.3f;     // Moderate self-burn for enemy cells
    private const float PLAYER_ON_ENEMY_MOD = 1.5f;       // Player heat is effective against enemies
    private const float ENEMY_ON_PLAYER_MOD = 1.2f;       // Enemy heat is effective against player
    private const float NEUTRAL_INTERACTION_MOD = 1.0f;   // Baseline for external creatures

    public static float GetTeamInteractionModifier(Creature source, Creature target)
    {
        if (source == null || target == null) return NEUTRAL_INTERACTION_MOD;

        if (source == target)
        {
            if (source.Team == Team.Player) return PLAYER_SELF_EFFECT_MOD;
            if (source.Team == Team.Enemy) return ENEMY_SELF_EFFECT_MOD;
            return 0.2f;
        }

        return GetTeamInteractionModifier(source.Team, target.Team, false);
    }

    public static float GetTeamInteractionModifier(Team sourceTeam, Team targetTeam, bool isSameCreature)
    {
        if (isSameCreature)
        {
            if (sourceTeam == Team.Player) return PLAYER_SELF_EFFECT_MOD;
            if (sourceTeam == Team.Enemy) return ENEMY_SELF_EFFECT_MOD;
            return 0.2f;
        }
        else
        {
            if (sourceTeam == Team.Player && targetTeam == Team.Enemy) return PLAYER_ON_ENEMY_MOD;
            if (sourceTeam == Team.Enemy && targetTeam == Team.Player) return ENEMY_ON_PLAYER_MOD;
            return NEUTRAL_INTERACTION_MOD; // Always radiates heat onto external creatures!
        }
    }
}