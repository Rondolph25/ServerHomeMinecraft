package org.serverhome.telemetry.paper;

import io.papermc.paper.threadedregions.scheduler.ScheduledTask;
import org.bukkit.Bukkit;
import org.bukkit.entity.Player;
import org.bukkit.event.EventHandler;
import org.bukkit.event.EventPriority;
import org.bukkit.event.Listener;
import org.bukkit.event.player.PlayerJoinEvent;
import org.bukkit.event.player.PlayerQuitEvent;
import org.bukkit.plugin.Plugin;
import org.serverhome.telemetry.Collector;
import java.util.Map;
import java.util.UUID;
import java.util.concurrent.ConcurrentHashMap;
import java.util.concurrent.TimeUnit;
import java.util.function.Function;

/** Folia scheduling: one entity-scheduler task per player (runs on the thread owning that player's region) and one async publisher. Only loaded on Folia. */
final class FoliaScheduling implements Listener {
	private final Plugin plugin;
	private final Collector collector;
	private final Function<Player, Collector.Observation> observe;
	private final Map<UUID, Player> tracked = new ConcurrentHashMap<>();

	private FoliaScheduling(Plugin plugin, Collector collector, Function<Player, Collector.Observation> observe) {
		this.plugin = plugin; this.collector = collector; this.observe = observe;
	}

	static void start(Plugin plugin, Collector collector, Function<Player, Collector.Observation> observe) {
		FoliaScheduling scheduling = new FoliaScheduling(plugin, collector, observe);
		Bukkit.getPluginManager().registerEvents(scheduling, plugin);
		for (Player p : Bukkit.getOnlinePlayers()) scheduling.track(p);
		Bukkit.getAsyncScheduler().runAtFixedRate(plugin, task -> collector.publish(scheduling.tracked.keySet()), 250, 250, TimeUnit.MILLISECONDS);
	}

	private void track(Player p) {
		tracked.put(p.getUniqueId(), p);
		p.getScheduler().runAtFixedRate(plugin, task -> tick(p, task), () -> tracked.remove(p.getUniqueId(), p), 1L, 1L);
	}

	private void tick(Player p, ScheduledTask task) {
		if (tracked.get(p.getUniqueId()) != p) { task.cancel(); return; }
		collector.observe(observe.apply(p));
	}

	@EventHandler(priority = EventPriority.MONITOR)
	public void join(PlayerJoinEvent e) { track(e.getPlayer()); }

	@EventHandler(priority = EventPriority.MONITOR)
	public void quit(PlayerQuitEvent e) { tracked.remove(e.getPlayer().getUniqueId(), e.getPlayer()); }
}
