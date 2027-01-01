# Platform topology and access

This page is the map of an NCode Identity deployment: what each part is called, how the parts relate and who may manage
them. Start here, then read [Tenants and cells](https://identity.ncode.io/concepts/tenants-and-cells/) for how a request
finds its tenant and how its data stays there.

## The model in one picture

Two questions place every tenant. *Who owns it?* A team does. *Where does it run?* In a cell. The two are independent:
one team's tenants can run in several cells, and one cell can hold tenants of many teams.

```mermaid
flowchart LR
    subgraph owns["Who owns it"]
        Acme["Team: acme"] --> Web["Child team: acme-web"]
        Globex["Team: globex"]
    end
    subgraph tenants["Tenants"]
        Test["acme-test"]
        Prod["acme-prod"]
        Gx["globex-prod"]
    end
    subgraph runs["Where it runs"]
        Us["Cell: us-1"]
        Eu["Cell: eu-1"]
    end
    Web --> Test
    Web --> Prod
    Globex --> Gx
    Test -. runs in .-> Us
    Prod -. runs in .-> Eu
    Gx -. runs in .-> Eu
```

A tenant belongs to exactly one team, which never changes, and lives in exactly one cell at a time.

## The words

| Word | What it is | How many |
| --- | --- | --- |
| **Platform** | The whole installation: every cell, and the global directory when there is one. It is the root of settings and authority. | One |
| **Cell** | One running deployment: a host with its own database, Valkey and KMS keys, in one region. | One or more |
| **Control-plane cell** | The cell that holds the platform's administrators, teams and platform settings. | One per platform |
| **Workload cell** | Any other cell. It holds customers' tenants. | Any number |
| **Global directory** | A separate service that keeps names unique, records which cell holds each tenant and relays shared documents to the cells. | None with one cell, otherwise one |
| **Team** | A group of tenants with shared administrators, settings and limits, usually one customer. A team can sit beneath another team. | Any number |
| **Tenant** | One isolated OpenID provider, with its own issuer, keys, users and clients. | Any number |
| **Client** | An application that requests tokens from a tenant. | Any number per tenant |
| **Resource server** | An API that accepts a tenant's tokens. | Any number per tenant |
| **Principal** | Who is acting: a user, or a client acting for itself. | Any number per tenant |
| **Node** | A place where a role can be assigned: the platform, a cell, a team, a tenant, or a resource in a tenant. | One per resource |

Some of these words are easy to mix up:

- *Node* is a position in the authority hierarchy. It is not a server or a Kubernetes node.
- *Control plane* is not another name for the platform. It is the part of the platform that administers the rest.
- *Organization* is not part of this model. The grouping that stands for a customer is a team.
- *Root tenant* is the tenant a cell uses for its own administration. In the control-plane cell it is the *control-plane
  tenant*, whose users administer the platform. In a workload cell it is the *management tenant*, whose users administer
  that cell.

## Where the parts run

The smallest platform is one cell. It holds the control-plane tenant beside every other tenant, and it needs no
directory. A platform with more cells adds a global plane, made of the directory and a control-plane cell that holds no
customer's tenant.

```mermaid
flowchart TB
    Users["End users and applications"]
    Admins["Platform administrators"]
    subgraph platform["Platform"]
        subgraph global["Global plane"]
            Control["Control-plane cell<br/>control-plane tenant"]
            Directory["Global directory"]
        end
        subgraph workload["Workload cells"]
            Us["Cell: us-1<br/>management tenant<br/>acme-test"]
            Eu["Cell: eu-1<br/>management tenant<br/>acme-prod<br/>globex-prod"]
        end
    end
    Admins --> Control
    Users --> Us
    Users --> Eu
    Control -->|"publishes teams, roles and public keys"| Directory
    Directory -.->|"change feed"| Us
    Directory -.->|"change feed"| Eu
```

Each cell copies what it needs from the directory's change feed into its own database, and no cell calls another. That
decides what an outage stops:

| What is down | What keeps working | What stops |
| --- | --- | --- |
| A workload cell | Every other cell | Sign-in and management for that cell's tenants |
| The control-plane cell | Sign-in to every customer's tenant, and each workload cell's management through its own administrators | Changes to the platform and its teams, and new sign-ins by platform administrators |
| The global directory | Sign-in and management in every cell | Creating, deleting and moving tenants and teams |

[ADR-1411](decisions/1411-a-platform-is-a-global-directory-over-independent-cells-and-a-cells-tenants-share-one-database.md)
decides the directory and its cells, and
[ADR-1536](decisions/1536-a-platforms-global-plane-is-a-standalone-directory-and-a-dedicated-control-plane-cell-and-every-other-cell-runs-and-is-managed-on-its-own.md)
the isolation of the global plane.

## Who may manage what

Management authority is a stored role assignment: *this principal* has *this role* at *this node*. It holds at that node
and at everything beneath it, and never above or beside it.

```mermaid
flowchart TB
    Platform["Platform<br/>GlobalAdmin"] --> Team["Team<br/>TeamAdmin"]
    Platform --> Cell["Cell<br/>CellAdmin"]
    Team --> Child["Child team<br/>TeamAdmin"]
    Child --> Tenant["Tenant<br/>TenantAdmin"]
    Cell --> Tenant
    Tenant --> Client["Client<br/>Owner"]
    Tenant --> Api["Resource server<br/>Owner"]
```

A tenant therefore has two lines of administrators above it: those of its teams, and those of the cell that holds it.

| Role | Assigned at | Manages | Creates |
| --- | --- | --- | --- |
| `GlobalAdmin` | The platform | Everything | Anything |
| `TeamAdmin` | A team | The team, its child teams and their tenants | Child teams, tenants and what they hold |
| `CellAdmin` | A cell | Every tenant the cell holds | Tenants in its cell, only of a team whose `tenant_creation_cells` setting names the cell. Nothing inside a tenant ([#1512](https://github.com/NCodeGroup/Identity/issues/1512)) |
| `TenantAdmin` | A tenant | The tenant and everything in it | Clients, resource servers and other resources of the tenant |
| `Owner` | One resource | That resource and everything beneath it | Nothing |

In the example above, these people could manage these tenants:

| Who | `acme-test` in `us-1` | `acme-prod` in `eu-1` | `globex-prod` in `eu-1` |
| --- | --- | --- | --- |
| `GlobalAdmin` at the platform | Yes | Yes | Yes |
| `TeamAdmin` at `acme` | Yes | Yes | No |
| `CellAdmin` at `eu-1` | No | Yes | Yes |
| `TenantAdmin` at `acme-prod` | No | Yes | No |

[ADR-1417](decisions/1417-management-authority-is-a-role-assignment-at-a-node-of-the-platform-team-and-tenant-hierarchy.md)
decides the roles and the hierarchy, and
[ADR-1426](decisions/1426-a-team-can-nest-beneath-a-parent-team-and-its-subtree-is-walked-depth-first.md) how teams
nest.

## How a management request is checked

The token says who the caller is. The stored assignments say what the caller may do. The token's scopes only bind its
audience and grant nothing.

```mermaid
flowchart LR
    Request["Management<br/>request"] --> Token{"Valid<br/>token?"}
    Token -- No --> Unauthorized["401"]
    Token -- Yes --> Node["Take the node<br/>from the route"]
    Node --> Role{"Role at the node<br/>or above it?"}
    Role -- No --> Forbidden["403"]
    Role -- Yes --> Read["Read the<br/>resource"]
    Read --> Found{"Exists?"}
    Found -- No --> Missing["404"]
    Found -- Yes --> Done["Carry out<br/>the request"]
```

- *Who issues the token.* The control-plane tenant does, or the management tenant of the cell that receives the request.
  A token from a customer's tenant is refused.
- *Why `403` comes first.* A caller without authority gets the same answer whether or not the resource exists, so it
  can't probe for names
  ([ADR-1424](decisions/1424-a-management-route-authorizes-at-the-node-it-names-before-it-reads-through-replaceable-validators.md)).
- *How far a token reaches.* On a platform with a directory, every management token is bound to its client's key with
  DPoP, and each proof names one cell, so a cell can't reuse a token it receives at another cell.

[Call the management API](https://identity.ncode.io/guides/call-the-management-api/) shows a request from start to
finish.

## What keeps the parts apart

| Boundary | What enforces it |
| --- | --- |
| Between tenants in one cell | Every query is limited to one tenant unless the code states why it reads across them, and PostgreSQL row-level security enforces the same rule. Each tenant has its own keys. |
| Between cells | Each cell has its own database, Valkey and KMS keys, and no cell calls another. |
| Between a cell and the directory | The cell proves its identity with its own private key and receives a short-lived token that only the directory accepts. A workload cell writes only its own record and the records of the tenants it holds. |
| Between customers and the platform | The control-plane tenant signs in the platform's administrators. No customer's tenant can issue a token for the management API. |

An end user's access to an application is a separate matter: the tenant signs the user in and issues the token, and the
management roles on this page play no part in it. [Sign users in](https://identity.ncode.io/guides/sign-in-users/)
covers it.

## Where to go next

- [Tenants and cells](https://identity.ncode.io/concepts/tenants-and-cells/): how a request finds its tenant, and how
  the data stays there.
- [Settings](https://identity.ncode.io/concepts/settings/): how a setting passes from the platform through the teams to
  a tenant and its clients.
- [Secrets and keys](https://identity.ncode.io/concepts/secrets-and-keys/): the keys that protect each tenant.
- [Run tenants](https://identity.ncode.io/guides/run-tenants/): create a tenant in a team.
