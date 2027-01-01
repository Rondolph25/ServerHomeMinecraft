package org.serverhome.telemetry.forge;

import org.serverhome.telemetry.Collector;

import java.util.UUID;

public final class ForgeCombatEvidence {
	private ForgeCombatEvidence() {}

	public static boolean acceptedDirectMelee(boolean playerAttack, boolean directPlayerAttacker, boolean canceled, double finalDamage) {
		return !canceled && playerAttack && directPlayerAttacker && Double.isFinite(finalDamage) && finalDamage > 0;
	}

	public static boolean recordAcceptedHit(Collector collector, UUID attacker, boolean playerAttack,
												boolean directPlayerAttacker, boolean canceled, double finalDamage) {
		if (!acceptedDirectMelee(playerAttack, directPlayerAttacker, canceled, finalDamage)) return false;
		collector.hit(attacker);
		return true;
	}
}
