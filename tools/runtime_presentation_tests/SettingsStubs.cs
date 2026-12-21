namespace UnityEngine
{
    public class GameObject
    {
        public int Id;
        public int GetInstanceID()=>Id;
        public UI.Graphic View;
        public T GetComponent<T>() where T:class=>View as T;
        public bool activeInHierarchy=true;
        public UI.Button Added;
        public UI.Button AddComponent(Type t)=>Added=new();
    }
    public class CanvasRenderer {public float Alpha=1; public float GetInheritedAlpha()=>Alpha;}
    public static class Application {public static bool isFocused=true;}
}
namespace UnityEngine.Events
{
    public class UnityAction
    {
        public Action Click;
        public static explicit operator UnityAction(Action f)=>new(){Click=f};
    }
}
namespace UnityEngine.UI
{
    public class Graphic:Component
    {
        public object Parent;
        public T GetComponentInParent<T>(bool includeInactive) where T:class=>Parent as T;
        public GameObject gameObject=new();
        public bool raycastTarget;
        public bool isActiveAndEnabled=true;
        public CanvasRenderer canvasRenderer=new();
    }
    public class Selectable:Component {public enum Transition { None }}
    public struct Navigation {public enum Mode {None} public Mode mode;}
    public class Button:Selectable
    {
        public Transition transition;
        public Navigation navigation;
        public Graphic targetGraphic;
        public Button Cast<T>()=>this;
        public ClickEvent onClick=new();
        public class ClickEvent {
            public Events.UnityAction Listener;
            public void AddListener(Events.UnityAction f)=>Listener=f;
        }
    }
}
namespace Il2Cpp
{
    public class SettingWindowContent {
        public bool isActiveAndEnabled=true;
        public UnityEngine.GameObject root=new();
        public UnityEngine.Transform transform=new();
        public void show(){}
        public void ButtonClose(){}
        public void HideMenu(){}
    }
}
namespace Il2CppNaninovel
{
    public class GameSettingsPreviewPrinter {public UI.Reveal RevealableText=new();public UnityEngine.UI.Graphic revealableText=new();}
}
namespace LilyMod
{
    static class DialogueVisualPatch {
        public static int Count;
        internal static void ApplyAllTracked()=>Count++;
    }
}
