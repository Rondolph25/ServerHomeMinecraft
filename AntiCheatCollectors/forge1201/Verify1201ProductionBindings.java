import java.nio.file.*;
import java.util.*;
import java.util.jar.*;
import java.util.regex.*;
import org.objectweb.asm.*;
import org.objectweb.asm.tree.*;

public class Verify1201ProductionBindings {
    static Map<String,ClassNode> cache = new HashMap<>();
    static List<JarFile> jars = new ArrayList<>();
    static ClassNode read(String name) throws Exception {
        if(cache.containsKey(name)) return cache.get(name);
        for (var jar : jars) {
            var entry=jar.getJarEntry(name+".class");
            if(entry != null) { var node=new ClassNode(); try (var in=jar.getInputStream(entry)) {new ClassReader(in).accept(node, ClassReader.SKIP_CODE | ClassReader.SKIP_DEBUG | ClassReader.SKIP_FRAMES);} cache.put(name,node); return node; }
        }
        try (var in = ClassLoader.getSystemResourceAsStream(name + ".class")) {
            if (in != null) { var node = new ClassNode(); new ClassReader(in).accept(node, ClassReader.SKIP_CODE | ClassReader.SKIP_DEBUG | ClassReader.SKIP_FRAMES); cache.put(name, node); return node; }
        }
        return null;
    }
    static boolean method(String owner, String name, String desc, Set<String> seen) throws Exception {
        if(!seen.add(owner)) return false;
        ClassNode node=read(owner); if(node==null) return false;
        if(node.methods.stream().anyMatch(m -> m.name.equals(name) && m.desc.equals(desc))) return true;
        if(name.equals("<init>")) return false;
        if(node.superName != null && method(node.superName,name,desc,seen)) return true;
        for(String i: node.interfaces) if(method(i,name,desc,seen)) return true;
        return false;
    }
    static boolean field(String owner, String name, String desc, Set<String> seen) throws Exception {
        if(!seen.add(owner)) return false;
        ClassNode node=read(owner); if(node==null) return false;
        if(node.fields.stream().anyMatch(f -> f.name.equals(name) && f.desc.equals(desc))) return true;
        if(node.superName != null && field(node.superName,name,desc,seen)) return true;
        for(String i: node.interfaces) if(field(i,name,desc,seen)) return true;
        return false;
    }
    public static void main(String[] args) throws Exception {
        jars.add(new JarFile(args[0]));
        jars.add(new JarFile(args[2]));
        try (var walk=Files.walk(Path.of(args[1]))) { walk.filter(p->p.toString().endsWith(".jar") && !p.toString().equals(args[0])).forEach(p->{try{jars.add(new JarFile(p.toFile()));}catch(Exception e){throw new RuntimeException(e);}}); }
        int checked=0; Set<String> unique=new TreeSet<>();
        try(var mod=new JarFile(args[2])) {
            for(var entries=mod.entries();entries.hasMoreElements();) { var e=entries.nextElement();
                if(!e.getName().endsWith(".class") || !e.getName().startsWith("org/serverhome/telemetry/forge/")) continue;
                var node=new ClassNode(); try(var in=mod.getInputStream(e)){new ClassReader(in).accept(node,ClassReader.SKIP_DEBUG|ClassReader.SKIP_FRAMES);}
                for(var m:node.methods) for(var ins:m.instructions) {
                    if(ins instanceof MethodInsnNode x && (x.owner.startsWith("net/minecraft/") || x.owner.startsWith("net/minecraftforge/"))) {
                        if(!method(x.owner,x.name,x.desc,new HashSet<>())) throw new AssertionError("Missing method "+x.owner+"."+x.name+x.desc);
                        unique.add("method "+x.owner+"."+x.name+x.desc);
                    } else if(ins instanceof FieldInsnNode x && (x.owner.startsWith("net/minecraft/") || x.owner.startsWith("net/minecraftforge/"))) {
                        if(!field(x.owner,x.name,x.desc,new HashSet<>())) throw new AssertionError("Missing field "+x.owner+"."+x.name+":"+x.desc);
                        unique.add("field "+x.owner+"."+x.name+":"+x.desc);
                    }
                }
            }
        }
        if (unique.isEmpty()) throw new AssertionError("No production bindings checked");
        unique.forEach(System.out::println); System.out.println("VERIFIED " + unique.size() + " production Minecraft/Forge bindings");
        for(var j:jars) j.close();
    }
}
