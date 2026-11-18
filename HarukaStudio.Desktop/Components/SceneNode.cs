namespace HarukaStudio.Desktop;

public class SceneNode(string text)
{
    public string Text { get; } = text;
    public SceneNode Parent { get; private set; }
    public List<SceneNode> Nodes { get; } = [];
    public bool Checked { get; set; }
    public bool Expanded { get; set; }

    public void Add(SceneNode child)
    {
        for (var ancestor = this; ancestor != null; ancestor = ancestor.Parent)
            if (ancestor == child) return;
        child.Parent?.Nodes.Remove(child);
        child.Parent = this;
        Nodes.Add(child);
    }
}

public sealed class GameObjectTreeNode(GameObject gameObject) : SceneNode(gameObject.m_Name)
{
    public readonly GameObject gameObject = gameObject;
}
