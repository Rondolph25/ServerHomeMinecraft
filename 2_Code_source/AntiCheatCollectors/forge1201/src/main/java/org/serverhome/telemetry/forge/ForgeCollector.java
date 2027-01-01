package org.serverhome.telemetry.forge;

import net.minecraftforge.fml.common.Mod;
import net.minecraftforge.fml.loading.FMLEnvironment;
import net.minecraftforge.api.distmarker.Dist;
import net.minecraftforge.eventbus.api.EventPriority;
import net.minecraftforge.eventbus.api.SubscribeEvent;
import net.minecraftforge.common.MinecraftForge;
import net.minecraftforge.event.TickEvent;
import net.minecraftforge.event.server.ServerStoppedEvent;
import net.minecraftforge.event.entity.player.PlayerEvent;
import net.minecraftforge.event.entity.EntityTeleportEvent;
import net.minecraftforge.event.entity.living.LivingDamageEvent;
import net.minecraftforge.event.entity.living.LivingKnockBackEvent;
import net.minecraft.server.level.ServerPlayer;
import net.minecraft.tags.BlockTags;
import net.minecraft.world.damagesource.DamageTypes;
import net.minecraft.world.effect.MobEffects;
import net.minecraft.world.level.block.Blocks;
import net.minecraft.world.level.block.state.BlockState;
import org.serverhome.telemetry.Collector;
import java.nio.file.Path;
import java.util.ArrayList;
import java.util.logging.Logger;

@Mod("serverhome_anticheat")
public final class ForgeCollector {
	private final Collector collector;
	public ForgeCollector() {
		if (FMLEnvironment.dist == Dist.DEDICATED_SERVER) {
			collector = new Collector(Path.of(".").toAbsolutePath().normalize(), "forge", Logger.getLogger("ServerHomeTelemetry")::warning);
			MinecraftForge.EVENT_BUS.register(this);
		} else collector = null;
	}
	@SubscribeEvent public void stop(ServerStoppedEvent event) { collector.close(); }
	@SubscribeEvent public void respawn(PlayerEvent.PlayerRespawnEvent event) { if (event.getEntity() instanceof ServerPlayer p) collector.grace(p.getUUID()); }
	@SubscribeEvent public void changeWorld(PlayerEvent.PlayerChangedDimensionEvent event) { if (event.getEntity() instanceof ServerPlayer p) collector.grace(p.getUUID()); }
	@SubscribeEvent public void teleport(EntityTeleportEvent event) { if (event.getEntity() instanceof ServerPlayer p) collector.grace(p.getUUID()); }
	@SubscribeEvent(priority = EventPriority.LOWEST, receiveCanceled = false) public void damage(LivingDamageEvent event) {
		if (event.getEntity().level().isClientSide || event.isCanceled()) return;
		if (event.getAmount() > 0 && event.getEntity() instanceof ServerPlayer victim) collector.grace(victim.getUUID());
		if (event.getSource().getDirectEntity() instanceof ServerPlayer attacker && attacker != event.getEntity()) {
			ForgeCombatEvidence.recordAcceptedHit(collector, attacker.getUUID(), event.getSource().is(DamageTypes.PLAYER_ATTACK), true, event.isCanceled(), event.getAmount());
		}
	}
	@SubscribeEvent(priority = EventPriority.LOWEST, receiveCanceled = false) public void knockback(LivingKnockBackEvent event) {
		if (!event.isCanceled() && !event.getEntity().level().isClientSide && event.getEntity() instanceof ServerPlayer p) collector.grace(p.getUUID());
	}
	@SubscribeEvent public void tick(TickEvent.ServerTickEvent event) {
		if (event.phase != TickEvent.Phase.END) return;
		var players = new ArrayList<Collector.Observation>();
		for (ServerPlayer p : event.getServer().getPlayerList().getPlayers()) {
			BlockState support = p.getBlockStateOn();
			boolean specialBlock = support.is(BlockTags.ICE) || support.is(Blocks.SOUL_SAND) || support.is(Blocks.SOUL_SOIL) || support.is(Blocks.HONEY_BLOCK) || support.is(Blocks.SLIME_BLOCK) || support.is(Blocks.COBWEB) || support.is(Blocks.SCAFFOLDING) || support.is(Blocks.POWDER_SNOW);
			boolean movementEffect = p.hasEffect(MobEffects.MOVEMENT_SPEED) || p.hasEffect(MobEffects.LEVITATION) || p.hasEffect(MobEffects.JUMP) || p.hasEffect(MobEffects.SLOW_FALLING) || p.hasEffect(MobEffects.DOLPHINS_GRACE);
			String reason = ForgeMovementContext.classify(p.isPassenger(), p.getAbilities().mayfly || p.getAbilities().flying, p.isCreative() || p.isSpectator(), p.isInWater(), p.isInLava(), p.onClimbable(), specialBlock, movementEffect);
			players.add(new Collector.Observation(p.getUUID(), p.getGameProfile().getName(), p.level().dimension().location().toString(), p.getX(), p.getY(), p.getZ(), p.isFallFlying(), !reason.isEmpty(), reason, true, true, true));
		}
		collector.tick(players);
	}
}
