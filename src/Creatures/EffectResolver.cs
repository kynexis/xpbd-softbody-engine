using Godot;

namespace SpaceSurvival.Creatures;
public static class EffectResolver
{
	// These constants define our interaction matrix.
	private const float PLAYER_SELF_EFFECT_MOD = 0.1f;    // Player's own cells have minimal thermal impact on them.
	private const float ENEMY_SELF_EFFECT_MOD = 0.5f;     // Enemy cells have a moderate self-impact.
	private const float PLAYER_ON_ENEMY_MOD = 1.5f;       // Player is more effective against enemies.
	private const float ENEMY_ON_PLAYER_MOD = 1.2f;       // Enemies are slightly more effective against the player.
	private const float NEUTRAL_INTERACTION_MOD = 1.0f;   // Baseline for all other interactions.

	// This function is the single source of truth for all team-based interactions.
	public static float GetTeamInteractionModifier(Creature source, Creature target)
	{
		// Self-inflicted effects (not currently used for heat transfer, but good to have)
		if (source == target)
		{
			if (source.Team == Team.Player) return PLAYER_SELF_EFFECT_MOD;
			if (source.Team == Team.Enemy) return ENEMY_SELF_EFFECT_MOD;
			return NEUTRAL_INTERACTION_MOD;
		}
		// External effects (the core of our new system)
		else
		{
			if (source.Team == Team.Player && target.Team == Team.Enemy) return PLAYER_ON_ENEMY_MOD;
			if (source.Team == Team.Enemy && target.Team == Team.Player) return ENEMY_ON_PLAYER_MOD;
			
			// Add more specific rules here as needed (e.g., Player vs Neutral, Enemy vs Enemy)
			
			// Default for any unhandled interaction (e.g. Player vs Neutral)
			return NEUTRAL_INTERACTION_MOD;
		}
	}
}
