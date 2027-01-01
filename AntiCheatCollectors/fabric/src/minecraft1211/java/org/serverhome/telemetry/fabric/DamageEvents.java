package org.serverhome.telemetry.fabric;

import net.fabricmc.fabric.api.entity.event.v1.ServerLivingEntityEvents;
import net.minecraft.server.level.ServerPlayer;
import net.minecraft.world.damagesource.DamageTypes;
import org.serverhome.telemetry.Collector;

final class DamageEvents {
	static boolean combatAvailable() { return true; }
	static void register(Collector collector) {
		ServerLivingEntityEvents.AFTER_DEATH.register((entity, source) -> {
			if (entity instanceof ServerPlayer player) collector.grace(player.getUUID());
			if (source.is(DamageTypes.PLAYER_ATTACK) && source.getDirectEntity() instanceof ServerPlayer player) collector.hit(player.getUUID());
		});
		ServerLivingEntityEvents.AFTER_DAMAGE.register((entity, source, baseDamage, damageTaken, blocked) -> {
			if (entity instanceof ServerPlayer player && damageTaken > 0) collector.grace(player.getUUID());
			if (!blocked && damageTaken > 0 && source.is(DamageTypes.PLAYER_ATTACK) && source.getDirectEntity() instanceof ServerPlayer player) collector.hit(player.getUUID());
		});
	}
}
