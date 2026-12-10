using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using log4stash.Configuration;
using log4stash.SmartFormatters;

namespace log4stash.Bulk
{
    public class LogBulkSet : ILogBulkSet
    {
        private readonly object _syncRoot = new object();
        private List<InnerBulkOperation> _bulk = new List<InnerBulkOperation>();

        public int Count
        {
            get
            {
                lock (_syncRoot)
                {
                    return _bulk.Count;
                }
            }
        }

        public void AddEventToBulk(Dictionary<string, object> logEvent, LogEventSmartFormatter indexNameFormat,
            LogEventSmartFormatter indexTypeFormat, IndexOperationParamsDictionary indexOperationParams)
        {
            var indexName = indexNameFormat.Format(logEvent).ToLower();
            var indexType = indexTypeFormat.Format(logEvent);
            var indexOperationParamValues = indexOperationParams.ToDictionary(logEvent);

            var operation = new InnerBulkOperation
            {
                Document = logEvent,
                IndexName = indexName,
                IndexType = indexType,
                IndexOperationParams = indexOperationParamValues
            };

            lock (_syncRoot)
            {
                _bulk.Add(operation);
            }
        }

        public List<InnerBulkOperation> ResetBulk()
        {
            lock (_syncRoot)
            {
                if (_bulk.Count == 0)
                {
                    return new List<InnerBulkOperation>(0);
                }

                var currentBulk = _bulk;
                _bulk = new List<InnerBulkOperation>();
                return currentBulk;
            }
        }
    }
}
