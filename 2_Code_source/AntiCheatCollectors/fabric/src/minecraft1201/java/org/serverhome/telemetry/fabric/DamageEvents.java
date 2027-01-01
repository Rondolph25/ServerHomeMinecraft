package org.serverhome.telemetry.fabric;

import net.fabricmc.fabric.api.entity.event.v1.ServerLivingEntityEvents;
import net.minecraft.server.level.ServerPlayer;
import org.serverhome.telemetry.Collector;

final class DamageEvents {
	static boolean combatAvailable() { return false; }
	static void register(Collector collector) {
		ServerLivingEntityEvents.ALLOW_DAMAGE.register((entity, source, amount) -> {
			if (entity instanceof ServerPlayer player && amount > 0) collector.grace(player.getUUID());
			return true;
		});
		ServerLivingEntityEvents.AFTER_DEATH.register((entity, source) -> {
			if (entity instanceof ServerPlayer player) collector.grace(player.getUUID());
		});
	}
}
