import { app, InvocationContext } from '@azure/functions';

app.eventHub('EventHubFunction', {
    connection: 'ConnectionValue',
    eventHubName: 'EventHubNameValue',
    consumerGroup: 'ConsumerGroupValue',
    cardinality: 'many',
    handler: (messages: unknown[], context: InvocationContext): void => {
        for (const message of messages) {
            context.log('Processed Event Hubs message:', message);
        }
    }
});
