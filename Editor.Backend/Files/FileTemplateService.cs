using System.Text.RegularExpressions;

namespace Editor.Backend.Files;

/// <summary>
/// Alpha-safe C# item templates for the React assets browser. The bodies mirror
/// the frozen WinForms templates under <c>Editor/Templates/.cs/*.tmpl</c> without
/// reading or modifying that directory at runtime. Only a single validated class
/// name is substituted; no other caller text reaches the generated source.
/// </summary>
public static class FileTemplateService
{
    /// <summary>Canonical, case-sensitive template kinds exposed to tool manifests.</summary>
    public static readonly string[] Kinds =
    {
        "Component",
        "DataComponent",
        "SystemComponent",
        "Manager",
        "Script",
    };

    private static readonly Regex ClassNamePattern = new(
        @"^[A-Za-z_][A-Za-z0-9_]*$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Dictionary<string, string> Bodies =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["Component"] = ComponentBody,
            ["DataComponent"] = DataComponentBody,
            ["SystemComponent"] = SystemComponentBody,
            ["Manager"] = ManagerBody,
            ["Script"] = ScriptBody,
        };

    /// <summary>
    /// Human-readable labels for the assets context menu. Kept here so the backend
    /// command metadata and the frontend bundle tests share one canonical vocabulary.
    /// </summary>
    public static readonly (string Kind, string Label)[] MenuLabels =
    {
        ("Component", "New C# Component"),
        ("DataComponent", "New C# Data Component"),
        ("SystemComponent", "New C# System Component"),
        ("Manager", "New C# Manager"),
        ("Script", "New C# Script"),
    };

    public static bool IsKnownKind(string? kind)
        => !string.IsNullOrWhiteSpace(kind) && Bodies.ContainsKey(kind.Trim());

    /// <summary>
    /// Validates and returns a safe C# class name. The WinForms generator strips an
    /// extension with <c>Path.GetFileNameWithoutExtension</c>; here any path character,
    /// whitespace, or non-identifier character is rejected instead of being silently
    /// rewritten into a different destination path.
    /// </summary>
    public static string ValidateClassName(string? className)
    {
        if (string.IsNullOrWhiteSpace(className) || !ClassNamePattern.IsMatch(className.Trim()))
        {
            throw new ArgumentException(
                $"'{className}' is not a valid C# class name.",
                nameof(className));
        }

        return className.Trim();
    }

    public static string Render(string kind, string className)
    {
        if (!IsKnownKind(kind))
        {
            throw new ArgumentException($"'{kind}' is not a supported template kind.", nameof(kind));
        }

        var name = ValidateClassName(className);
        return Bodies[kind.Trim()].Replace("{ClassName}", name, StringComparison.Ordinal);
    }

    private const string ComponentBody = """
        using Engine.Core.ECS;
        using System;
        using System.Collections.Generic;
        using System.Linq;
        using System.Text;
        using System.Threading.Tasks;


            public class {ClassName} : GameComponent
            {

                // gameObject is an accessible field to find the parent object of the component. 
                // parent is an accessible field to find the parent game object of the attached gameObject. 


                //for better ecs, it is best practice that components tend not to hold methods and are strictly data containers. 
                // however, helper methods can be useful, but the larger the component file is, the more space in ram it takes up. 
                //which is relatively insignificant, but if performance is an issue it is something to consider. 


                //for serialization, expose persistent data as public instance fields or public read/write properties.
                //private backing fields are not serialized, so data kept only there will not be saved or loaded.

                //use [Browsable(false)] to hide things from the inspector. 

                //if you want to create your own custom versions of already in engine components,
                //simply extend those instead of GameComponent


            }
        """;

    private const string DataComponentBody = """
        using Engine.Core.ECS;
        using Engine.Core.ECS.Components;
        using System;
        using System.Collections.Generic;
        using System.Linq;
        using System.Text;
        using System.Threading.Tasks;


            public class {ClassName} : DataComponent
            {

                // gameObject is an accessible field to find the parent object of the component. 
                // parent is an accessible field to find the parent game object of the attached gameObject. 


                //Datacomponents are strictly for use inside databases. if you need to hold strict data on a gameobject, 
                // datacomponents are the most efficient way to create various types of the same datatype.
                // for example, Tile data, Weapon data, Character Needs, Character Stats etc. once you create a datacomponent, 
                // you can create a database, based on that type inside the database viewer. the database is serialized, and loaded
                //in memory at runtime. it acts as a single source of truth for all data. 

                //all datacomponents have accessible fields called DatabaseReference, and DataReference. these fields are meant
                //to be used inside the inspector, to link your specific datacomponent on a gameobject, to a reference in the database. 


                //for example you create  a sword Data, that may have a damage, a reach, a material type etc. 
                //you create a SwordData database in the database viewer. you can populate it, with all the different swords in your game
                //then, simply attach a SwordData component to whichever gameobject you want to have a sword, select your database reference, 
                //then your data reference from the dropdowns in the inspector. and now your datacomponent has a reference to a specific 
                //serialized datacomponent. which can be referenced at runtime. 




                //for serialization, expose persistent data as public instance fields or public read/write properties.
                //private backing fields are not serialized, so data kept only there will not be saved or loaded.

                //use [Browsable(false)] to hide things from the inspector. use [DatabaseIgnore], for the database to ignore it in the viewer

                //if you want to create your own custom versions of already in engine components,
                //simply extend those instead of GameComponent



                /// display name MUST be used. it is the specific name of the data you are creating. for example, you create a sword data. 
                /// this specific components displayName could be Iron_Sword. or whatever you choose. 
                
                public override string DisplayName
                {
                    get;
                    set;
                }
            }
        """;

    private const string SystemComponentBody = """
        using Engine.Core.ECS;
        using Engine.Core.ECS.Components;
        using Microsoft.Xna.Framework.Graphics;
        using System;
        using System.Collections.Generic;
        using System.Linq;
        using System.Text;
        using System.Threading.Tasks;


            public class {ClassName} : GameSystem
            {


                //Systems Act on components. components in theory, shouldn't do things themselves. because you don't want 100 
                //components of the same type clogging up your threads. 

                //instead, a singular system is meant to act on all entities with those components, and manipulate or 
                //do things with the data inside them. 

            

                // ContextScene is an accessible field to get access to the currentScene. it is the easiest way to get access
                // to all entities in the scene if thats something you're interested in. 
            

                public override IComponentQuery RequiredComponents
                {
                    get;
                    set;
                }

                

                public {ClassName}()
                {

                    //initliaze your required component query. 
                    //queries can look like this: RequiredComponents = Query.Has<TransformComponent>();
                    //or they can be as complex as you'd like: 
                    //RequiredComponents = Query
                    //   .Has<PhysicsBodyComponent>()
                    //   .And<TransformComponent>()
                    //   .And(Query
                    //       .Or(
                    //           Query.Has<BoxColliderComponent>(),
                    //           Query.Has<CircleColliderComponent>(),
                    //           Query.Has<PolygonColliderComponent>()
                    //           )
                    //       );

                    // .Has, and .And are effectively the same, in saying that the entity must have that component. the Or query returns 
                    //true if any of the queries inside it, are true. 

                    //if enabled the systems manager will attempt to run the update
                    IsEnabled = true;
                    //if usedInEditor = true, it will run, even when the simulation is not active. 
                    UsedInEditor = false;
                    //this determines when the updatemethod is called. 
                    UpdatePolicy = SystemUpdatePolicy.FrameUpdate;

                }


                // the Systems Manager passes a hashset of all entities in a given scene with the required components
                // for this system to act on.so you can always assume, you are atleast being passed the entities, 
                //that have those components. 
                //despite the deltatime, update is always passed the correct corresponding time from the system manager, based on this
                //systems update policy. 
                public override void Update(HashSet<GameObject> gameObjects, float deltaTime)
                {

                    // example:

                    //foreach(var gameObject in gameObjects)
                    //{
                    //    gameObject.GetComponent<TransformComponent>().Rotation++;
                    //}


                }


                //if you need to access components to draw things, via monogames texcture2d or whatever, call them in the render method
                //as the render method is called in the draw method, to draw things to the screen. 
                public override void Render(HashSet<GameObject> gameObjects, SpriteBatch spriteBatch)
                {
                   
                }

            }
        """;

    private const string ManagerBody = """
        using Engine.Core.ECS;
        using Engine.Core.ECS.Components;
        using Engine.Core.Runtime;
        using Microsoft.Xna.Framework.Graphics;
        using System;
        using System.Collections.Generic;
        using System.Linq;
        using System.Text;
        using System.Threading.Tasks;


            public class {ClassName} : GameManager
            {


                //Managers are meant to be singular objects within a scene that either act as sources of truth, or run specific things
                // that having a system would not make sense for. like keeping track of a global point total. 
                // Or a master list of bools for gameStates. 


                // ContextScene is an accessible field to get access to the currentScene. it is the easiest way to get access
                // to all entities or systems, or databases in the scene if thats something you're interested in. 

                //isActive is an accesible field, if not active, it will not run it's code within a scene. 

                //IsPersistent is metadata only in Alpha; it does not prevent shutdown when scenes are deactivated, unloaded, or switched.


                //initialize is called after the constructor, and whenever the manager is enabled. 
                public override void Initialize()
                {
                    throw new NotImplementedException();
                }

                //shutdown is called whenever a manager is disabled. 
                public override void Shutdown()
                {
                    throw new NotImplementedException();
                }


                //this is called everyframe. 
                public override void Update(float deltaTime)
                {
                    throw new NotImplementedException();
                }
            }
        """;

    private const string ScriptBody = """
        using Engine.Core.ECS;
        using Engine.Core.ECS.Components;
        using Engine.Core.Runtime;
        using Microsoft.Xna.Framework.Graphics;
        using System;
        using System.Collections.Generic;
        using System.Linq;
        using System.Text;
        using System.Threading.Tasks;


            public class {ClassName} : ScriptComponent
            {


                //ScriptComponents are technically not a great way to do things. however, for ease of use and similarity to
                //unity monobehaviours, script components exist and run on singular gameobjects per instance. 
                // they effectively combine components and systems into a singular class. and are NOT performant compared to using
                //components and seperate systems. but if you need one off behaviour, or just don't want to use ECS you can simply 
                //use scriptcomponents. 

                //like all components, you also have reference to gameObject which is the game object this component is attached to. 
                // as well as parent, which is the parent of the gameobject. 

                // ContextScene is an accessible field to get access to the currentScene. it is the easiest way to get access
                // to all entities or systems, or databases in the scene if thats something you're interested in. 

                //isActive is an accesible field, if not active, it will not run it's code within a scene. 

                
                //this is called whenever the script component is set to active
                public override void OnEnable()
                {
                   
                }

                //this is called whenever the script component is set to not active. 
                public override void OnDisable()
                {
                   
                }


                //this is called the first frame of update. you can also check the field HasStarted if you'd like. 
                public override void Start()
                {
                   
                }

                //this is called every frame, in deltatime. 
                public override void Update()
                {
                   
                }


            }
        """;
}
