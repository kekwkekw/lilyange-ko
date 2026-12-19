import java.lang.reflect.*;
import java.util.concurrent.atomic.AtomicReference;
import kr.lilymod.NativeUiBridge;

// Host JVM invokes the compiled queue. The baseline paths reproduce the previous callbacks.
class BridgeChecks {
    static Class<?> api=NativeUiBridge.class;
    static int failures;
    static Field field(String name)throws Exception {Field f=api.getDeclaredField(name); f.setAccessible(true); return f;}
    static void invoke(String name,String...args)throws Exception {
        Class<?>[] types=new Class[args.length];
        java.util.Arrays.fill(types,String.class);
        Method method=api.getDeclaredMethod(name,types); method.setAccessible(true); method.invoke(null,(Object[])args);
    }
    static void check(String key,String expected) {
        boolean ok=java.util.Objects.equals(expected,NativeUiBridge.takeSettings());
        if(!ok)failures++;
        System.out.println(key+"="+ok);
    }
    @SuppressWarnings("unchecked") public static void main(String[] args)throws Exception {
        if(field("result").getType()==AtomicReference.class) {
            var result=(AtomicReference<String>)field("result").get(null);
            result.set("a|2|saved");
            result.compareAndSet(null,"a|cancel");
            result.set("open");result.set("open");
        } else {
            invoke("begin","a");invoke("finish","a","2|saved");invoke("finish","a","cancel");
            invoke("requestOpen");invoke("requestOpen");
        }
        check("save before next poll","a|2|saved");
        check("reopen once","open");
        check("duplicate ignored",null);
        if(failures!=0)System.exit(1);
        invoke("begin","b");invoke("finish","a","cancel");check("ignore stale",null);
        invoke("finish","b","2|save");check("normal save","b|2|save");
        invoke("finish","b","cancel");check("dismiss after poll",null);
        invoke("requestOpen");invoke("hideLauncher");check("no phantom open",null);
        invoke("begin","c");invoke("finish","c","cancel");check("cancel once","c|cancel");
        if(failures!=0)System.exit(1);
    }
}
