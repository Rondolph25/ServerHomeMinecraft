package org.serverhome.telemetry.forge;
import net.minecraftforge.fml.common.Mod;
import net.minecraftforge.fml.loading.FMLEnvironment;
import net.minecraftforge.api.distmarker.Dist;
import net.minecraftforge.eventbus.api.SubscribeEvent;
import net.minecraftforge.eventbus.api.EventPriority;
import net.minecraftforge.common.MinecraftForge;
import net.minecraftforge.event.TickEvent;
import net.minecraftforge.event.server.ServerStoppedEvent;
import net.minecraftforge.event.entity.player.PlayerEvent;
import net.minecraftforge.event.entity.EntityTeleportEvent;
import net.minecraftforge.event.entity.living.LivingDamageEvent;
import net.minecraft.server.level.ServerPlayer;
import net.minecraft.world.effect.MobEffects;
import net.minecraft.world.entity.LivingEntity;
import net.minecraft.world.damagesource.DamageSource;
import net.minecraft.world.damagesource.DamageTypes;
import org.serverhome.telemetry.Collector;
import java.nio.file.Path;
import java.util.ArrayList;
import java.util.logging.Logger;

@Mod("serverhome_anticheat")
public final class ForgeCollector {
    private static volatile boolean livingReady, playerReady;
    private static ForgeCollector instance;
    private final Collector collector;
    public ForgeCollector() {
        if (FMLEnvironment.dist == Dist.DEDICATED_SERVER) {
            collector = new Collector(Path.of(".").toAbsolutePath().normalize(), "forge", Logger.getLogger("ServerHomeTelemetry")::warning);
            instance = this;
            MinecraftForge.EVENT_BUS.register(this);
        } else {
            collector = null;
        }
    }
    public static void livingHookReady() { livingReady = true; }
    public static void playerHookReady() { playerReady = true; }
    public static void beginDamage(LivingEntity victim, DamageSource source) {
        if (victim.level().isClientSide) return;
        java.util.UUID attacker = null;
        if (source.is(DamageTypes.PLAYER_ATTACK) && source.getDirectEntity() instanceof ServerPlayer player && source.getEntity() == player && player != victim)
            attacker = player.getUUID();
        DamageFrames.enter(victim, source, attacker, victim.getHealth(), victim.getAbsorptionAmount());
    }
    public static void endDamage(LivingEntity victim, DamageSource source) {
        if (victim.level().isClientSide) return;
        java.util.UUID attacker = DamageFrames.exit(victim, source, victim.getHealth(), victim.getAbsorptionAmount());
        if (attacker != null && instance != null) instance.collector.hit(attacker);
    }
    @SubscribeEvent public void stop(ServerStoppedEvent event) { collector.close(); DamageFrames.endTick(); instance = null; }
    @SubscribeEvent public void respawn(PlayerEvent.PlayerRespawnEvent event) { if (event.getEntity() instanceof ServerPlayer p) collector.grace(p.getUUID()); }
    @SubscribeEvent public void changeWorld(PlayerEvent.PlayerChangedDimensionEvent event) { if (event.getEntity() instanceof ServerPlayer p) collector.grace(p.getUUID()); }
    @SubscribeEvent public void teleport(EntityTeleportEvent event) { if (event.getEntity() instanceof ServerPlayer p) collector.grace(p.getUUID()); }
    @SubscribeEvent public void tick(TickEvent.ServerTickEvent event) {
        if (event.phase != TickEvent.Phase.END) return;
        DamageFrames.endTick();
        var players = new ArrayList<Collector.Observation>();
        for (ServerPlayer p : event.getServer().getPlayerList().getPlayers()) {
            String reason = "";
            if (p.isPassenger()) reason = "vehicle";
            else if (p.getAbilities().mayfly || p.getAbilities().flying) reason = "flight";
            else if (p.isCreative() || p.isSpectator()) reason = "gamemode";
            else if (p.isInWater()) reason = "water";
            else if (p.hasEffect(MobEffects.MOVEMENT_SPEED) || p.hasEffect(MobEffects.LEVITATION)) reason = "effect";
            players.add(new Collector.Observation(p.getUUID(), p.getGameProfile().getName(), p.level().dimension().location().toString(), p.getX(), p.getY(), p.getZ(), p.isFallFlying(), !reason.isEmpty(), reason, true, livingReady && playerReady, true));
        }
        collector.tick(players);
    }
    @SubscribeEvent(priority = EventPriority.LOWEST, receiveCanceled = true) public void damage(LivingDamageEvent e) {
        if (!e.getEntity().level().isClientSide) DamageFrames.event(e.getEntity(), e.getSource(), () -> !e.isCanceled() && e.getAmount() > 0);
        if (e.getAmount() > 0) {
            if (e.getEntity() instanceof ServerPlayer player) collector.grace(player.getUUID());
        }
    }
}
