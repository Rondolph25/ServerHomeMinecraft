package org.serverhome.telemetry.neoforge;
import net.neoforged.fml.common.Mod;
import net.neoforged.bus.api.EventPriority;
import net.neoforged.bus.api.SubscribeEvent;
import net.neoforged.neoforge.common.NeoForge;
import net.neoforged.neoforge.event.TickEvent;
import net.neoforged.neoforge.event.server.ServerStoppedEvent;
import net.neoforged.neoforge.event.entity.player.PlayerEvent;
import net.neoforged.neoforge.event.entity.EntityTeleportEvent;
import net.neoforged.neoforge.event.entity.living.LivingDamageEvent;
import net.minecraft.server.level.ServerPlayer;
import net.minecraft.world.effect.MobEffects;
import net.minecraft.world.damagesource.DamageTypes;
import org.serverhome.telemetry.Collector;
import java.nio.file.Path;
import java.util.ArrayList;
import java.util.logging.Logger;

@Mod("serverhome_anticheat")
public final class NeoForgeCollector {
	private final Collector collector = new Collector(Path.of(".").toAbsolutePath().normalize(), "neoforge", Logger.getLogger("ServerHomeTelemetry")::warning);
	public NeoForgeCollector() { NeoForge.EVENT_BUS.register(this); }
	@SubscribeEvent public void stop(ServerStoppedEvent event) { collector.close(); }
	@SubscribeEvent public void respawn(PlayerEvent.PlayerRespawnEvent event) { if (event.getEntity() instanceof ServerPlayer p) collector.grace(p.getUUID()); }
	@SubscribeEvent public void changeWorld(PlayerEvent.PlayerChangedDimensionEvent event) { if (event.getEntity() instanceof ServerPlayer p) collector.grace(p.getUUID()); }
	@SubscribeEvent public void teleport(EntityTeleportEvent event) { if (event.getEntity() instanceof ServerPlayer p) collector.grace(p.getUUID()); }
	@SubscribeEvent public void tick(TickEvent.ServerTickEvent event) {
		if (event.phase != TickEvent.Phase.END) return;
		var players = new ArrayList<Collector.Observation>();
		for (ServerPlayer p : event.getServer().getPlayerList().getPlayers()) {
			String reason = "";
			if (p.isPassenger()) reason = "vehicle";
			else if (p.getAbilities().mayfly || p.getAbilities().flying) reason = "flight";
			else if (p.isCreative() || p.isSpectator()) reason = "gamemode";
			else if (p.isInWater()) reason = "water";
			else if (p.hasEffect(MobEffects.MOVEMENT_SPEED) || p.hasEffect(MobEffects.LEVITATION)) reason = "effect";
			players.add(new Collector.Observation(p.getUUID(), p.getGameProfile().getName(), p.level().dimension().location().toString(), p.getX(), p.getY(), p.getZ(), p.isFallFlying(), !reason.isEmpty(), reason, true, true, true));
		}
		collector.tick(players);
	}
	// Before 1.21 the single damage event fires after reductions and is cancellable; canceled events are skipped by the bus.
	@SubscribeEvent(priority = EventPriority.LOWEST) public void damage(LivingDamageEvent e) {
		if (e.getAmount() > 0) {
			if (e.getEntity() instanceof ServerPlayer player) collector.grace(player.getUUID());
			if (e.getSource().is(DamageTypes.PLAYER_ATTACK) && e.getSource().getDirectEntity() instanceof ServerPlayer player) collector.hit(player.getUUID());
		}
	}
}
