package org.serverhome.telemetry.forge;

public final class ForgeMovementContext {
	private ForgeMovementContext() {}

	public static String classify(boolean vehicle, boolean flight, boolean gameMode, boolean water, boolean lava,
								  boolean climbable, boolean specialBlock, boolean movementEffect) {
		if (vehicle) return "vehicle";
		if (flight) return "flight";
		if (gameMode) return "gamemode";
		if (water) return "water";
		if (lava) return "lava";
		if (climbable) return "climbable";
		if (specialBlock) return "special-block";
		if (movementEffect) return "effect";
		return "";
	}
}
