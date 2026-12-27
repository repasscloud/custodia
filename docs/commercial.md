# Commercial model — proposals, not approved prices

Privacy-first, self-hosted and perpetual. One codebase; industry templates not separate licence SKUs. No per-asset fees, no monthly mandatory subscription. Customers can stay on purchased compatible versions.

| Proposed edition | Deployment | Concurrent users | Initial AUD price (ex GST) |
| --- | --- | ---: | ---: |
| Standalone | Local SQLite | 1 | $299 |
| Small Business | Self-hosted API | 5 | $999 |
| Business | Self-hosted API | 25 | $2,499 |
| Professional | Self-hosted API | 100 | $4,999 |
| Enterprise | Self-hosted API | Unlimited | $9,999 |

Optional annual maintenance and support provisionally 20% of purchase price. Sales commission proposal 25% of sale ex GST; legal and commercial approval required. Prices are hypotheses not customer-validated.

Active API sessions consume concurrent seats, **not** the number of employees/students represented in data. One person uses one seat on all their devices ([when a seat is freed](adr/0002-concurrent-seats.md)). Enterprise unlimited is subject to organisation/site licensing terms.

Existing RePass Cloud licence server manages commerce/catalogue, entitlement and signature. It issues Custodia licences for the shared editions ([contract](licensing-contract.md)); none is sold until Custodia 1.0.0 ships, and Standalone has no licence format yet. No independent payment or licensing server in Custodia.
