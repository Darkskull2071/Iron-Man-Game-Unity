using System.Collections.Generic;
using UnityEngine;

namespace IronManGame
{
    /// <summary>
    /// NavMesh readiness (v0.1.21): a hand-authored waypoint
    /// graph over the tunnel base + tunnel + valley, with A*
    /// pathfinding and line-of-sight smoothing. No guards yet
    /// (Tucker's call) — this is the pathing data they will
    /// use, so adding a guard later is "spawn agent, call
    /// FindPath" instead of a navigation project.
    ///
    /// Why not Unity NavMesh: runtime baking needs the
    /// com.unity.ai.navigation package (NavMeshSurface), an
    /// extra download + reflection surface for a world that
    /// is built from code and delivered by the auto-updater.
    /// The waypoint graph is deterministic, zero-package and
    /// matches the known layout exactly. If guards later
    /// need free-roam steering, swap FindPath's internals
    /// for NavMesh.CalculatePath — callers won't change.
    /// </summary>
    public class NavGraph
    {
        public class Node
        {
            public string Name;
            public Vector3 Position;
            public readonly List<int> Links = new List<int>();
        }

        private readonly List<Node> _nodes = new List<Node>();
        private readonly Dictionary<string, int> _byName =
            new Dictionary<string, int>();

        public int NodeCount => _nodes.Count;
        public IReadOnlyList<Node> Nodes => _nodes;

        public int AddNode(string name, Vector3 position)
        {
            int index = _nodes.Count;
            _nodes.Add(new Node
            {
                Name = name,
                Position = position
            });
            _byName[name] = index;
            return index;
        }

        public void Link(string a, string b)
        {
            int ia, ib;
            if (!_byName.TryGetValue(a, out ia)
                || !_byName.TryGetValue(b, out ib))
            {
                Debug.LogWarning("NavGraph: unknown link "
                    + a + " <-> " + b);
                return;
            }
            if (!_nodes[ia].Links.Contains(ib))
                _nodes[ia].Links.Add(ib);
            if (!_nodes[ib].Links.Contains(ia))
                _nodes[ib].Links.Add(ia);
        }

        public int NearestNode(Vector3 position)
        {
            int best = -1;
            float bestDist = float.MaxValue;
            for (int i = 0; i < _nodes.Count; i++)
            {
                float d = Vector3.Distance(
                    _nodes[i].Position, position);
                if (d < bestDist)
                {
                    bestDist = d;
                    best = i;
                }
            }
            return best;
        }

        /// <summary>A* between two world positions via their
        /// nearest nodes. Returns waypoints including the
        /// exact start/end, line-of-sight smoothed so agents
        /// cut corners where the way is clear. Empty list =
        /// no route (should not happen on this graph).</summary>
        public List<Vector3> FindPath(Vector3 from, Vector3 to)
        {
            var path = new List<Vector3>();
            int start = NearestNode(from);
            int goal = NearestNode(to);
            if (start < 0 || goal < 0) return path;

            int count = _nodes.Count;
            var cameFrom = new int[count];
            var gScore = new float[count];
            var closed = new bool[count];
            for (int i = 0; i < count; i++)
            {
                cameFrom[i] = -1;
                gScore[i] = float.MaxValue;
            }
            gScore[start] = 0f;
            var open = new List<int> { start };
            while (open.Count > 0)
            {
                // Graph is tiny (~25 nodes): linear min-scan
                // beats heap bookkeeping.
                int current = open[0];
                float bestF = float.MaxValue;
                foreach (int candidate in open)
                {
                    float f = gScore[candidate]
                        + Vector3.Distance(
                            _nodes[candidate].Position,
                            _nodes[goal].Position);
                    if (f < bestF)
                    {
                        bestF = f;
                        current = candidate;
                    }
                }
                if (current == goal) break;
                open.Remove(current);
                closed[current] = true;
                foreach (int next in _nodes[current].Links)
                {
                    if (closed[next]) continue;
                    float tentative = gScore[current]
                        + Vector3.Distance(
                            _nodes[current].Position,
                            _nodes[next].Position);
                    if (tentative >= gScore[next]) continue;
                    cameFrom[next] = current;
                    gScore[next] = tentative;
                    if (!open.Contains(next)) open.Add(next);
                }
            }
            if (goal != start && cameFrom[goal] < 0)
                return path; // unreachable

            var chain = new List<int>();
            for (int at = goal; at >= 0; at = cameFrom[at])
            {
                chain.Add(at);
                if (at == start) break;
            }
            chain.Reverse();
            path.Add(from);
            foreach (int index in chain)
                path.Add(_nodes[index].Position);
            path.Add(to);
            return Smooth(path);
        }

        /// <summary>Drop waypoints that a straight, unobstructed
        /// walk makes redundant (capsule-height raycast).</summary>
        private static List<Vector3> Smooth(List<Vector3> path)
        {
            if (path.Count <= 2) return path;
            var result = new List<Vector3> { path[0] };
            int anchor = 0;
            for (int i = 2; i < path.Count; i++)
            {
                if (!HasLineOfSight(path[anchor], path[i]))
                {
                    result.Add(path[i - 1]);
                    anchor = i - 1;
                }
            }
            result.Add(path[path.Count - 1]);
            return result;
        }

        private static bool HasLineOfSight(Vector3 a, Vector3 b)
        {
            Vector3 from = a + Vector3.up * 1.0f;
            Vector3 to = b + Vector3.up * 1.0f;
            Vector3 delta = to - from;
            float dist = delta.magnitude;
            if (dist < 0.01f) return true;
            // Ignore hits very close to either end (the agent
            // is standing there / heading there).
            RaycastHit[] hits = Physics.RaycastAll(
                from, delta / dist, dist);
            foreach (RaycastHit hit in hits)
            {
                if (hit.distance > 0.6f
                    && hit.distance < dist - 0.6f
                    && !hit.collider.isTrigger)
                    return false;
            }
            return true;
        }

        /// <summary>Authored graph for the current layout:
        /// tunnel base (chamber/hall/crossroads/alcoves),
        /// escape tunnel, valley path, workshop, beacon.
        /// Node Y is floor height; valley nodes sample the
        /// FastNoise terrain via the supplied height func.</summary>
        public static NavGraph Build(
            System.Func<float, float, float> terrainHeight)
        {
            var graph = new NavGraph();
            // Tunnel base (floor y=0).
            graph.AddNode("chamber", new Vector3(0f, 0f, 5.9f));
            graph.AddNode("forge", new Vector3(4.2f, 0f, 5.9f));
            graph.AddNode("storage", new Vector3(-4.2f, 0f, 5.9f));
            graph.AddNode("hall", new Vector3(0f, 0f, -1f));
            graph.AddNode("bench", new Vector3(-1.6f, 0f, -1f));
            graph.AddNode("crossroads", new Vector3(0f, 0f, -9.3f));
            graph.AddNode("scrapRoom", new Vector3(-9.14f, 0f, -9.3f));
            graph.AddNode("fuelRoom", new Vector3(9.14f, 0f, -9.3f));
            graph.AddNode("door", new Vector3(0f, 0f, -12.4f));
            // Escape tunnel.
            graph.AddNode("tunnelA", new Vector3(0f, 0f, -18f));
            graph.AddNode("tunnelB", new Vector3(0f, 0f, -25f));
            graph.AddNode("tunnelC", new Vector3(0f, 0f, -31f));
            // Valley (terrain height).
            AddValley(graph, "mouth", 0f, -37f, terrainHeight);
            AddValley(graph, "pathA", 2f, -48f, terrainHeight);
            AddValley(graph, "workshop", 16f, -52f, terrainHeight);
            AddValley(graph, "pathB", 2f, -62f, terrainHeight);
            AddValley(graph, "westField", -20f, -62f, terrainHeight);
            AddValley(graph, "eastField", 28f, -72f, terrainHeight);
            AddValley(graph, "pathC", 1f, -80f, terrainHeight);
            AddValley(graph, "beacon", 0f, -95f, terrainHeight);

            graph.Link("chamber", "forge");
            graph.Link("chamber", "storage");
            graph.Link("chamber", "hall");
            graph.Link("hall", "bench");
            graph.Link("hall", "crossroads");
            graph.Link("crossroads", "scrapRoom");
            graph.Link("crossroads", "fuelRoom");
            graph.Link("crossroads", "door");
            graph.Link("door", "tunnelA");
            graph.Link("tunnelA", "tunnelB");
            graph.Link("tunnelB", "tunnelC");
            graph.Link("tunnelC", "mouth");
            graph.Link("mouth", "pathA");
            graph.Link("pathA", "workshop");
            graph.Link("pathA", "pathB");
            graph.Link("pathB", "westField");
            graph.Link("pathB", "eastField");
            graph.Link("workshop", "eastField");
            graph.Link("pathB", "pathC");
            graph.Link("westField", "pathC");
            graph.Link("pathC", "beacon");
            return graph;
        }

        private static void AddValley(NavGraph graph, string name,
            float x, float z,
            System.Func<float, float, float> terrainHeight)
        {
            float y = terrainHeight != null
                ? terrainHeight(x, z) : 0f;
            graph.AddNode(name, new Vector3(x, y, z));
        }
    }
}
