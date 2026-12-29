using Engine.Core.ECS.Components.UI;
using Microsoft.Xna.Framework.Content;
using Microsoft.Xna.Framework.Graphics;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace Engine.Core.ECS.Systems
{
    public class UIRenderSystem : GameSystem
    {
        public override IComponentQuery RequiredComponents
        {
            get; set;
        }

        public HashSet<GameObject> Canvases = new HashSet<GameObject>();

        public List<GameObject> ScreenSpaceCanvases = new List<GameObject>();
        public List<GameObject> WorldSpaceCanvases = new List<GameObject>();

        public bool NeedsToBeSorted = true;

        // BF29: identity signature of the canvas entity set the current
        // Screen/World split was built from; re-sorted only when it drifts.
        private bool _hasCanvasSetSignature;
        private int _lastCanvasSetSignature;

        public UIRenderSystem()
        {
            RequiredComponents = Query.Has<UICanvasComponent>();
            UsedInEditor = true;
            UpdatePolicy = SystemUpdatePolicy.FrameUpdate;
        }

        public void Initialize(ContentManager cm)
        {
            foreach(var canvas in Canvases)
            {
                if(canvas.GetComponent<UICanvasComponent>().isInitialized)
                    continue;

                LoadSprites(canvas, cm);
                canvas.GetComponent<UICanvasComponent>().isInitialized = true;
            }
        }

        public void LoadSprites(GameObject go, ContentManager cm)
        {
            var canva = go.GetComponent<UICanvasComponent>();

            canva.LoadSprites(cm);

        }

        
        

        public override void Update(HashSet<GameObject> gameObjects, float deltaTime)
        {
            if(ContextScene == null)
                return;

            // BF29: the Screen/World split is pure derived state. Rebuild it
            // only when the canvas entity set actually changed (or the sort
            // was explicitly requested) instead of clearing and refilling the
            // lists every frame.
            unchecked
            {
                int signature = gameObjects.Count;
                foreach(var go in gameObjects)
                {
                    if(go == null)
                        continue;

                    var canvas = go.GetComponent<UICanvasComponent>();
                    int itemHash = System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(go);
                    itemHash = itemHash * 31 + (canvas?.SortOrder ?? 0);
                    itemHash = itemHash * 31 + (canvas != null ? (int)canvas.Space : -1);
                    signature ^= itemHash;
                }

                if(NeedsToBeSorted || !_hasCanvasSetSignature || signature != _lastCanvasSetSignature)
                {
                    _lastCanvasSetSignature = signature;
                    _hasCanvasSetSignature = true;
                    NeedsToBeSorted = false;
                    SortCanvases(gameObjects);
                }
            }
        }


        public void Render(SpriteBatch sb, ContentManager cm ,UISpace space)
        {
           
            if(space == UISpace.Screen)
            {
                foreach(var canvas in ScreenSpaceCanvases)
                {
                    canvas.GetComponent<UICanvasComponent>().Render(sb, cm);
                }
            }
            else if(space == UISpace.World)
            {
                foreach(var canvas in WorldSpaceCanvases)
                {
                    canvas.GetComponent<UICanvasComponent>().Render(sb, cm);
                }

            }
            
            

        }



        public void SortCanvases(HashSet<GameObject> gameObjects)
        {
            // Clear existing lists to prevent duplication or stale tracking
            ScreenSpaceCanvases.Clear();
            WorldSpaceCanvases.Clear();

            foreach(var go in gameObjects)
            {
                var canvasComp = go.GetComponent<UICanvasComponent>();
                if(canvasComp == null)
                    continue;

                if(canvasComp.Space == UISpace.Screen)
                {
                    ScreenSpaceCanvases.Add(go);
                }
                else if(canvasComp.Space == UISpace.World)
                {
                    WorldSpaceCanvases.Add(go);
                }
            }

            // Deterministic draw order: SortOrder ascending (lower draws first,
            // higher draws on top), ties broken by stable canvas identity.
            ScreenSpaceCanvases.Sort(CompareCanvasDrawOrder);
            WorldSpaceCanvases.Sort(CompareCanvasDrawOrder);
        }

        private static int CompareCanvasDrawOrder(GameObject? a, GameObject? b)
        {
            int orderA = a?.GetComponent<UICanvasComponent>()?.SortOrder ?? 0;
            int orderB = b?.GetComponent<UICanvasComponent>()?.SortOrder ?? 0;
            int cmp = orderA.CompareTo(orderB);
            if(cmp != 0)
                return cmp;

            cmp = (a?.Id ?? Guid.Empty).CompareTo(b?.Id ?? Guid.Empty);
            if(cmp != 0)
                return cmp;

            return string.CompareOrdinal(a?.Name, b?.Name);
        }

    }
}
