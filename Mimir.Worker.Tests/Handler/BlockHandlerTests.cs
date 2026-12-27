using Microsoft.Extensions.Options;
using Mimir.MongoDB.Bson;
using Mimir.MongoDB.Services;
using Mimir.Shared.Client;
using Mimir.Shared.Services;
using Mimir.Worker.Handler;
using MongoDB.Driver;
using Moq;

namespace Mimir.Worker.Tests.Handler;

public class BlockHandlerTests
{
    // Shape of odin block 20777700, whose tx carried no action and stalled the worker.
    [Fact]
    public async Task Transaction_Without_Actions_Is_Stored_And_Block_Index_Advances()
    {
        const long blockIndex = 20777700;
        const string txId = "fc8fa262a7bd8fa608d3c2858f2bb4860cb32c9bcd5a8cb7016893cc0e46d980";
        const string signer = "0xb8c3a5E4bc03d187a18A6CDC79452A8cF1127004";

        var syncedIndex = blockIndex - 1;
        var synced = new TaskCompletionSource<long>();
        List<TransactionDocument>? stored = null;

        var db = new Mock<IMongoDbService>();
        db.Setup(x =>
                x.GetLatestBlockIndexAsync(
                    BlockHandler.PollerType,
                    BlockHandler.collectionName,
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(async () =>
            {
                // Yield like real I/O; the worker loop would otherwise never leave StartAsync.
                await Task.Delay(1);
                return syncedIndex;
            });
        db.Setup(x => x.IsExistAgentAsync(It.IsAny<Libplanet.Crypto.Address>())).ReturnsAsync(true);
        db.Setup(x => x.IsExistNCGBalanceAsync(It.IsAny<Libplanet.Crypto.Address>()))
            .ReturnsAsync(true);
        db.Setup(x =>
                x.UpsertTransactionsManyAsync(
                    It.IsAny<List<TransactionDocument>>(),
                    It.IsAny<IClientSessionHandle?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Callback(
                (List<TransactionDocument> docs, IClientSessionHandle? _, CancellationToken _) =>
                    stored = docs
            );
        db.Setup(x =>
                x.UpdateLatestBlockIndexAsync(
                    It.IsAny<MetadataDocument>(),
                    It.IsAny<IClientSessionHandle?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Callback(
                (MetadataDocument doc, IClientSessionHandle? _, CancellationToken _) =>
                {
                    syncedIndex = doc.LatestBlockIndex;
                    synced.TrySetResult(doc.LatestBlockIndex);
                }
            );

        var client = new Mock<IHeadlessGQLClient>();
        client
            .Setup(x =>
                x.GetTipAsync(It.IsAny<CancellationToken>(), It.IsAny<Libplanet.Crypto.Address?>())
            )
            .ReturnsAsync(
                (
                    new GetTipResponse
                    {
                        NodeStatus = new NodeStatus { Tip = new Tip { Index = blockIndex } },
                    },
                    ""
                )
            );
        client
            .Setup(x =>
                x.GetBlocksAsync((int)blockIndex, It.IsAny<int>(), It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(
                (
                    new GetBlocksResponse
                    {
                        BlockQuery = new BlockQuery
                        {
                            Blocks =
                            [
                                new Block
                                {
                                    Index = blockIndex,
                                    Hash = "00",
                                    Miner = signer,
                                    StateRootHash = "00",
                                    Timestamp = "2026-12-26T20:53:14.99605+00:00",
                                    Transactions =
                                    [
                                        new BlockTransaction
                                        {
                                            Id = txId,
                                            Signer = signer,
                                            PublicKey = "00",
                                            Signature = "00",
                                            Timestamp = "2026-12-26T20:52:55+00:00",
                                            Actions = [],
                                            UpdatedAddresses = [],
                                        },
                                    ],
                                },
                            ],
                        },
                    },
                    ""
                )
            );
        client
            .Setup(x =>
                x.GetTransactionStatusesAsync(
                    It.IsAny<List<Libplanet.Types.Tx.TxId>>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync((new GetTransactionStatusesResponse(), ""));

        var handler = new BlockHandler(
            db.Object,
            client.Object,
            Mock.Of<IStateService>(),
            Mock.Of<IStateGetterService>(),
            Options.Create(new Configuration())
        );

        await handler.StartAsync(CancellationToken.None);
        try
        {
            Assert.Equal(blockIndex, await synced.Task.WaitAsync(TimeSpan.FromSeconds(10)));
        }
        finally
        {
            await handler.StopAsync(CancellationToken.None);
        }

        var transaction = Assert.Single(stored!);
        Assert.Equal(txId, transaction.TxId);
        Assert.Null(transaction.extractedActionValues);
        Assert.Empty(transaction.Object.Actions);
        db.Verify(x => x.UpsertActionTypeAsync(It.IsAny<string>()), Times.Never);
    }
}
