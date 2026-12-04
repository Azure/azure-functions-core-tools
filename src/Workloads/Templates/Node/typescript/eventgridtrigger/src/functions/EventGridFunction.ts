import { app, EventGridEvent, InvocationContext } from '@azure/functions';

app.eventGrid('EventGridFunction', {
    handler: (event: EventGridEvent, context: InvocationContext): void => {
        context.log('Processed Event Grid event:', event);
    }
});
