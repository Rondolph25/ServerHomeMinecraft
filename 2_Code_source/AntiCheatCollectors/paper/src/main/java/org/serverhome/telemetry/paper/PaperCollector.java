package org.serverhome.telemetry.paper;

import org.bukkit.Bukkit;
import org.bukkit.GameMode;
import org.bukkit.Location;
import org.bukkit.Material;
import org.bukkit.Tag;
import org.bukkit.World;
import org.bukkit.block.Block;
import org.bukkit.entity.Entity;
import org.bukkit.entity.Player;
import org.bukkit.event.EventHandler;
import org.bukkit.event.EventPriority;
import org.bukkit.event.Listener;
import org.bukkit.event.entity.EntityDamageByEntityEvent;
import org.bukkit.event.entity.EntityDamageEvent;
import org.bukkit.event.player.PlayerJoinEvent;
import org.bukkit.event.player.PlayerRespawnEvent;
import org.bukkit.event.player.PlayerTeleportEvent;
import org.bukkit.event.player.PlayerVelocityEvent;
import org.bukkit.plugin.java.JavaPlugin;
import org.bukkit.potion.PotionEffectType;
import org.bukkit.util.BoundingBox;
import org.bukkit.util.Vector;
import org.serverhome.telemetry.Collector;
import java.nio.file.Path;
import java.util.ArrayList;

public final class PaperCollector extends JavaPlugin implements Listener {
    private Collector collector;
    private boolean folia;
    @Override public void onEnable() {
        collector = new Collector(Path.of(".").toAbsolutePath().normalize(), "paper", message -> getLogger().warning(message));
        Bukkit.getPluginManager().registerEvents(this, this);
        folia = isFolia();
        // Folia has no main thread: each player is observed on the thread that owns its region, so dimensions keep ticking on their own cores.
        if (folia) FoliaScheduling.start(this, collector, PaperCollector::observation);
        else Bukkit.getScheduler().runTaskTimer(this, this::tick, 1L, 1L);
    }
    @Override public void onDisable() { if (collector != null) collector.close(); }
    private static boolean isFolia() {
        try { Class.forName("io.papermc.paper.threadedregions.RegionizedServer"); return true; } catch (ClassNotFoundException e) { return false; }
    }
    private void tick() {
        var players = new ArrayList<Collector.Observation>();
        for (Player p : Bukkit.getOnlinePlayers()) players.add(observation(p));
        collector.tick(players);
    }
    static Collector.Observation observation(Player p) {
        Location l = p.getLocation();
        String reason = "";
        if (p.isInsideVehicle()) reason = "vehicle";
        else if (p.getAllowFlight() || p.isFlying()) reason = "flight";
        else if (p.getGameMode() == GameMode.CREATIVE || p.getGameMode() == GameMode.SPECTATOR) reason = "gamemode";
        else if (p.isInWater()) reason = "water";
        else if (p.hasPotionEffect(PotionEffectType.SPEED) || p.hasPotionEffect(PotionEffectType.LEVITATION)) reason = "effect";
        return new Collector.Observation(p.getUniqueId(), p.getName(), l.getWorld().getUID().toString(), l.getX(), l.getY(), l.getZ(), p.isGliding(), !reason.isEmpty(), reason, true, true, true, airborne(p), true);
    }
    // Effects that legitimately keep a player off the ground without falling (resolved by name for 1.20.1 and 1.21.1).
    private static final PotionEffectType SLOW_FALLING = PotionEffectType.getByName("SLOW_FALLING");
    private static final PotionEffectType JUMP_BOOST = PotionEffectType.getByName("JUMP_BOOST") != null ? PotionEffectType.getByName("JUMP_BOOST") : PotionEffectType.getByName("JUMP");
    /** Server-side check, independent of the client-supplied on-ground flag: nothing solid below and no climbable, liquid or slowing block around the player. */
    private static boolean airborne(Player p) {
        // A block next to a region border may belong to another thread on Folia: treat it as "not airborne" rather than raising a false flag.
        try { return airborneUnsafe(p); } catch (RuntimeException e) { return false; }
    }
    private static boolean airborneUnsafe(Player p) {
        if (p.isRiptiding() || p.isSwimming() || p.isClimbing()
            || (SLOW_FALLING != null && p.hasPotionEffect(SLOW_FALLING)) || (JUMP_BOOST != null && p.hasPotionEffect(JUMP_BOOST))) return false;
        BoundingBox box = p.getBoundingBox();
        World world = p.getWorld();
        int x0 = (int) Math.floor(box.getMinX()), x1 = (int) Math.floor(box.getMaxX());
        int z0 = (int) Math.floor(box.getMinZ()), z1 = (int) Math.floor(box.getMaxZ());
        int below = (int) Math.floor(box.getMinY() - 0.1), feet = (int) Math.floor(box.getMinY()), head = (int) Math.floor(box.getMaxY());
        for (int x = x0; x <= x1; x++) for (int z = z0; z <= z1; z++) {
            if (!world.getBlockAt(x, below, z).isPassable()) return false;
            for (int y = feet; y <= head; y++) if (special(world.getBlockAt(x, y, z))) return false;
        }
        return true;
    }
    private static boolean special(Block b) {
        Material t = b.getType();
        return b.isLiquid() || Tag.CLIMBABLE.isTagged(t) || t == Material.COBWEB || t == Material.BUBBLE_COLUMN || t == Material.POWDER_SNOW || t == Material.SWEET_BERRY_BUSH;
    }
    @EventHandler(priority = EventPriority.MONITOR, ignoreCancelled = true)
    public void damage(EntityDamageEvent e) { if (e.getEntity() instanceof Player p && e.getFinalDamage() > 0) collector.grace(p.getUniqueId()); }
    @EventHandler(priority = EventPriority.MONITOR, ignoreCancelled = true)
    public void melee(EntityDamageByEntityEvent e) {
        if ((e.getCause() == EntityDamageEvent.DamageCause.ENTITY_ATTACK || e.getCause() == EntityDamageEvent.DamageCause.ENTITY_SWEEP_ATTACK) && e.getDamager() instanceof Player p && e.getFinalDamage() > 0)
            hit(p, e.getEntity());
    }
    private void hit(Player p, Entity victim) {
        try { hitUnsafe(p, victim); } catch (RuntimeException e) { if (!folia) throw e; }
    }
    private void hitUnsafe(Player p, Entity victim) {
        Location eye = p.getEyeLocation();
        BoundingBox box = victim.getBoundingBox();
        double dx = Math.max(box.getMinX() - eye.getX(), Math.max(0, eye.getX() - box.getMaxX()));
        double dy = Math.max(box.getMinY() - eye.getY(), Math.max(0, eye.getY() - box.getMaxY()));
        double dz = Math.max(box.getMinZ() - eye.getZ(), Math.max(0, eye.getZ() - box.getMaxZ()));
        Vector toCenter = box.getCenter().subtract(eye.toVector());
        double angle = toCenter.lengthSquared() < 1e-6 ? 0 : Math.toDegrees(eye.getDirection().angle(toCenter));
        collector.hit(p.getUniqueId(), Math.sqrt(dx * dx + dy * dy + dz * dz), angle);
    }
    @EventHandler(priority = EventPriority.MONITOR, ignoreCancelled = true)
    public void teleport(PlayerTeleportEvent e) { collector.grace(e.getPlayer().getUniqueId()); }
    @EventHandler(priority = EventPriority.MONITOR)
    public void join(PlayerJoinEvent e) { collector.grace(e.getPlayer().getUniqueId()); }
    @EventHandler(priority = EventPriority.MONITOR)
    public void respawn(PlayerRespawnEvent e) { collector.grace(e.getPlayer().getUniqueId()); }
    @EventHandler(priority = EventPriority.MONITOR, ignoreCancelled = true)
    public void velocity(PlayerVelocityEvent e) { collector.grace(e.getPlayer().getUniqueId()); }
}
