using UnityEngine;
namespace Il2CppSystem.Collections.Generic { public class List<T>:System.Collections.Generic.List<T>{} }
namespace Il2CppSystem { public record Tuple<T,U>(T Item1,U Item2); public class Nullable<T>{public T Value;public bool HasValue=true;} }
namespace Il2CppNaninovel {
 public record struct PlaybackSpot(string ScriptName,int LineIndex,int InlineIndex);
 public class ChoiceState {public string Id, Summary, OnSelectScript;}
 public class BacklogMessage:Component {public string Message,Author,Voice; public PlaybackSpot rollbackSpot;}
}
namespace Il2CppNaninovel.UI {
 public class AuthorNamePanel:Component {}
 public class ChoiceHandlerButton:Component {}
 public class BacklogPanel:Component {public bool AddChoices=true; public BacklogMessage LastMessage;}
 public class RevealableTextPrinterPanel:Component {public bool isActiveAndEnabled=true; public AuthorNamePanel AuthorNamePanel=new(); public Reveal RevealableText=new();}
 public class Reveal {public string Text; public float RevealProgress=1;public bool Revealing;}
}
